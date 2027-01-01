using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using V2Flux.Core;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

[NotInParallel]
public sealed class AntiBypassGuardTests
{
    private sealed class FakeEgressGuard : IEgressGuard
    {
        public bool IsArmed { get; private set; }
        public string PlatformName => "test/wfp";
        public int ArmCalls { get; private set; }
        public int PromoteCalls { get; private set; }
        public int DisarmCalls { get; private set; }
        public bool? LastIsKillSwitchBlock { get; private set; }
        public bool FailArm { get; set; }

        public Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
        {
            ArmCalls++;
            LastIsKillSwitchBlock = options.IsKillSwitchBlock;
            if (FailArm)
            {
                return Task.FromResult(EgressGuardResult.Failure("mock arm failed"));
            }
            IsArmed = true;
            return Task.FromResult(EgressGuardResult.Success("armed"));
        }

        public Task<EgressGuardResult> PromoteToKillSwitchBlockAsync(EgressGuardOptions options)
        {
            PromoteCalls++;
            LastIsKillSwitchBlock = options.IsKillSwitchBlock;
            return Task.FromResult(EgressGuardResult.Success("promoted"));
        }

        public Task<EgressGuardResult> DisarmAsync()
        {
            DisarmCalls++;
            IsArmed = false;
            return Task.FromResult(EgressGuardResult.Success("disarmed"));
        }

        public Task<EgressGuardResult> RecoverStaleAsync()
        {
            IsArmed = false;
            return Task.FromResult(EgressGuardResult.Success("recovered"));
        }
    }

    private static async Task WithGuardAsync(bool ksEnabled, bool abEnabled, Func<GuardCoordinator, FakeEgressGuard, V2FluxItem, Task> body)
    {
        var config = ConfigTextHandler.Config;
        var previous = config.V2FluxItem;
        var settings = new V2FluxItem
        {
            KillSwitchEnabled = ksEnabled,
            AntiBypassEnabled = abEnabled,
            KillSwitchAllowLan = true,
        };
        config.V2FluxItem = settings;
        try
        {
            var fake = new FakeEgressGuard();
            var coordinator = new GuardCoordinator(fake, static () => { }, () => Task.CompletedTask);
            await body(coordinator, fake, settings);
        }
        finally
        {
            config.V2FluxItem = previous;
        }
    }

    [Test]
    public Task KsOffAbOn_ArmsOnManagedStart_DisarmsOnNormalStopAndCrash()
        => WithGuardAsync(ksEnabled: false, abEnabled: true, async (coord, fake, _) =>
        {
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(fake.IsArmed).IsTrue();
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsFalse(); // Not a Kill Switch block banner!

            await coord.OnCoreStoppedAsync();
            await Assert.That(fake.IsArmed).IsFalse();
            await Assert.That(coord.IsAntiBypassArmed).IsFalse();

            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();

            // With KS OFF, a crash MUST release Anti-Bypass so the user is not trapped offline.
            await coord.OnCoreFailedAsync("unexpected-core-exit", static () => { });
            await Assert.That(fake.IsArmed).IsFalse();
            await Assert.That(coord.IsAntiBypassArmed).IsFalse();
            await Assert.That(coord.IsArmed).IsFalse();
        });

    [Test]
    public Task ModeTransitions_OffToTunnelToStrictToOff_WorkSeamlessly()
        => WithGuardAsync(ksEnabled: false, abEnabled: false, async (coord, fake, _) =>
        {
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.Off);
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(fake.IsArmed).IsFalse();

            // Off -> TunnelOnly while running arms ActiveTunnel immediately (IsKillSwitchBlock = false).
            var toTunnel = await coord.SetKillSwitchModeAsync(KillSwitchMode.TunnelOnly);
            await Assert.That(toTunnel.Success).IsTrue();
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.TunnelOnly);
            await Assert.That(fake.IsArmed).IsTrue();
            await Assert.That(fake.LastIsKillSwitchBlock == false).IsTrue();
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsFalse();

            // TunnelOnly -> Strict keeps ActiveTunnel armed without dropping or re-arming.
            var armsBeforeStrict = fake.ArmCalls;
            var toStrict = await coord.SetKillSwitchModeAsync(KillSwitchMode.Strict);
            await Assert.That(toStrict.Success).IsTrue();
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.Strict);
            await Assert.That(fake.ArmCalls).IsEqualTo(armsBeforeStrict);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();

            // Strict -> Off disarms immediately.
            var toOff = await coord.SetKillSwitchModeAsync(KillSwitchMode.Off);
            await Assert.That(toOff.Success).IsTrue();
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.Off);
            await Assert.That(fake.IsArmed).IsFalse();
            await Assert.That(coord.IsAntiBypassArmed).IsFalse();
        });

    [Test]
    public Task StrictMode_CrashPromotesToKillSwitchBlock_AndDisarmReleases()
        => WithGuardAsync(ksEnabled: true, abEnabled: true, async (coord, fake, _) =>
        {
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.Strict);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
            var disarmsBeforeCrash = fake.DisarmCalls;

            // Crash seamlessly promotes ActiveTunnel -> KillSwitchBlock without dropping WFP.
            await coord.OnCoreFailedAsync("unexpected-core-exit", static () => { });
            await Assert.That(fake.IsArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsTrue();
            await Assert.That(coord.IsAntiBypassArmed).IsFalse();
            await Assert.That(fake.PromoteCalls).IsEqualTo(1);
            await Assert.That(fake.LastIsKillSwitchBlock).IsTrue();
            await Assert.That(fake.DisarmCalls).IsEqualTo(disarmsBeforeCrash);

            // StopPair keeps the KillSwitchBlock armed.
            await coord.OnCoreStoppedAsync();
            await Assert.That(fake.IsArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsTrue();

            // Switching to TunnelOnly after crash (no running tunnel) disarms WFP.
            await coord.SetKillSwitchModeAsync(KillSwitchMode.TunnelOnly);
            await Assert.That(coord.Mode).IsEqualTo(KillSwitchMode.TunnelOnly);
            await Assert.That(fake.IsArmed).IsFalse();
            await Assert.That(coord.IsArmed).IsFalse();
        });

    [Test]
    public Task KsOnAbOn_TurningKsOffWhileTunnelHealthyKeepsAntiBypassArmed()
        => WithGuardAsync(ksEnabled: true, abEnabled: true, async (coord, fake, _) =>
        {
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();

            var result = await coord.SetKillSwitchAsync(false);
            await Assert.That(result.Success).IsTrue();
            await Assert.That(coord.Enabled).IsFalse();
            await Assert.That(fake.IsArmed).IsTrue();
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsFalse();
            await Assert.That(fake.DisarmCalls).IsEqualTo(0);

            // Subsequent stop releases Anti-Bypass.
            await coord.OnCoreStoppedAsync();
            await Assert.That(fake.IsArmed).IsFalse();
        });

    [Test]
    public Task NonManagedStartDisarmsActiveAntiBypass()
        => WithGuardAsync(ksEnabled: false, abEnabled: true, async (coord, fake, _) =>
        {
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();

            await coord.OnCoreStartedAsync(isManagedTun: false);
            await Assert.That(fake.IsArmed).IsFalse();
            await Assert.That(coord.IsAntiBypassArmed).IsFalse();
        });

    [Test]
    [Arguments("vEthernet (WSL (Hyper-V firewall))", "Hyper-V Virtual Ethernet Adapter", true)]
    [Arguments("vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter #2", true)]
    [Arguments("vEthernet (DockerNAT)", "Hyper-V Virtual Ethernet Adapter #3", true)]
    [Arguments("docker0", "Docker virtual bridge", true)]
    [Arguments("Wi-Fi", "Intel(R) Wi-Fi 6 AX201 160MHz", false)]
    [Arguments("Ethernet", "Realtek PCIe GbE Family Controller", false)]
    [Arguments("v2flux_tun", "Wintun Userspace Tunnel", false)]
    [Arguments("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", true)]
    public async Task IsVirtualizationInterface_ClassifiesAdaptersAccurately(string name, string description, bool expected)
    {
        var actual = WindowsWfpGuard.IsVirtualizationInterface(name, description, "v2flux_tun");
        await Assert.That(actual).IsEqualTo(expected);
    }

    [Test]
    public async Task GetVirtualizationHostCandidatePaths_ReturnsOnlyTrustedSystemAndProgramFilesPaths()
    {
        var paths = WindowsWfpGuard.GetVirtualizationHostCandidatePaths(@"C:\Windows", @"C:\Program Files");
        await Assert.That(paths).Contains(@"C:\Windows\System32\wslservice.exe");
        await Assert.That(paths).Contains(@"C:\Windows\System32\wslhost.exe");
        await Assert.That(paths).Contains(@"C:\Windows\System32\vmcompute.exe");
        await Assert.That(paths).Contains(@"C:\Program Files\Docker\Docker\resources\com.docker.backend.exe");
        await Assert.That(paths).Contains(@"C:\Program Files\Docker\Docker\resources\vpnkit.exe");
        await Assert.That(paths.Count).IsEqualTo(5);

        var empty = WindowsWfpGuard.GetVirtualizationHostCandidatePaths(null, string.Empty);
        await Assert.That(empty.Count).IsEqualTo(0);
    }

    [Test]
    public async Task MihomoFakeIpFilter_IncludesWslDockerHyperVInternalDomains()
    {
        var plan = new BridgePlan(
            2080, "user", "pass", 2081,
            Convert.ToBase64String(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray()),
            "main", "vless", "hash");
        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            plan,
            new ConvertedRules([], new ConversionReport()),
            Mode: MihomoMode.Rule,
            Tun: new TunSettings()));

        await Assert.That(yaml).Contains("'+.docker.internal'");
        await Assert.That(yaml).Contains("'+.mshome.net'");
        await Assert.That(yaml).Contains("'+.wsl.localhost'");
    }

    [Test]
    public async Task LinuxNftablesScript_PermitsContainerAndVmBridgesBeforeLanDnsDrop()
    {
        var script = KillSwitchRuleBuilder.BuildNftablesScript(
            new EgressGuardOptions("v2flux_tun", "mihomo", AllowLan: true, AllowDhcp: true));

        var bridgeIdx = script.IndexOf("oifname { \"docker*\", \"br-*\", \"podman*\", \"cni-podman*\", \"virbr*\" } accept", StringComparison.Ordinal);
        var dnsDropIdx = script.IndexOf("th dport { 53, 853 } drop", StringComparison.Ordinal);
        await Assert.That(bridgeIdx).IsGreaterThan(0);
        await Assert.That(dnsDropIdx).IsGreaterThan(bridgeIdx);
    }

    [Test]
    public Task KsBlockToActiveTunnel_RearmsWithCurrentTunOptions()
        => WithGuardAsync(ksEnabled: true, abEnabled: true, async (coord, fake, _) =>
        {
            // Crash arms KillSwitchBlock (when TUN may be absent).
            await coord.OnCoreFailedAsync("unexpected-core-exit", static () => { });
            await Assert.That(coord.IsArmed).IsTrue();
            var armsBeforeRecovery = fake.ArmCalls;

            // Recovery starts a new TUN -> MUST re-arm so the new TUN LUID/name is permitted.
            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
            await Assert.That(coord.IsArmed).IsFalse();
            await Assert.That(fake.ArmCalls).IsEqualTo(armsBeforeRecovery + 1);
        });

    [Test]
    public Task RefreshIfArmed_RearmsWhenArmedAndNoOpsWhenDisarmed()
        => WithGuardAsync(ksEnabled: false, abEnabled: true, async (coord, fake, settings) =>
        {
            // Disarmed -> no-op.
            var idle = await coord.RefreshIfArmedAsync();
            await Assert.That(idle.Success).IsTrue();
            await Assert.That(fake.ArmCalls).IsEqualTo(0);

            await coord.OnCoreStartedAsync(isManagedTun: true);
            await Assert.That(fake.ArmCalls).IsEqualTo(1);

            settings.KillSwitchAllowLan = false;
            var refreshed = await coord.RefreshIfArmedAsync();
            await Assert.That(refreshed.Success).IsTrue();
            await Assert.That(fake.ArmCalls).IsEqualTo(2);
            await Assert.That(coord.IsAntiBypassArmed).IsTrue();
        });

    [Test]
    public async Task WfpNetEventStructs_HaveExpected64BitLayout()
    {
        if (IntPtr.Size != 8)
        {
            return;
        }
        await Assert.That(Marshal.SizeOf<WindowsWfpNetEventMonitor.FwpmNetEventHeader1>()).IsEqualTo(144);
        await Assert.That(Marshal.SizeOf<WindowsWfpNetEventMonitor.FwpmNetEvent1>()).IsEqualTo(160);
        await Assert.That(Marshal.OffsetOf<WindowsWfpNetEventMonitor.FwpmNetEvent1>(nameof(WindowsWfpNetEventMonitor.FwpmNetEvent1.type))).IsEqualTo((IntPtr)144);
        await Assert.That(Marshal.OffsetOf<WindowsWfpNetEventMonitor.FwpmNetEvent1>(nameof(WindowsWfpNetEventMonitor.FwpmNetEvent1.eventDataPtr))).IsEqualTo((IntPtr)152);
        var classifyDropType = WindowsWfpNetEventMonitor.FwpmNetEventTypeClassifyDrop;
        await Assert.That(classifyDropType).IsEqualTo(3u);
    }

    [Test]
    public async Task WfpNetEventFormatters_ParseAppIdAndRemoteEndpoints()
    {
        var ntPathBytes = Encoding.Unicode.GetBytes("\\device\\harddiskvolume3\\windows\\system32\\curl.exe\0");
        await Assert.That(WindowsWfpNetEventMonitor.FormatAppId(ntPathBytes)).IsEqualTo("curl.exe");
        await Assert.That(WindowsWfpNetEventMonitor.FormatAppId([])).IsEqualTo("unknown");

        var v4Bytes = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(v4Bytes, 0x08080404u);
        var v4Endpoint = WindowsWfpNetEventMonitor.FormatRemoteEndpoint(
            WindowsWfpNetEventMonitor.FwpIpVersionV4,
            v4Bytes,
            443,
            WindowsWfpNetEventMonitor.FwpmNetEventFlagRemoteAddrSet | WindowsWfpNetEventMonitor.FwpmNetEventFlagRemotePortSet);
        await Assert.That(v4Endpoint).IsEqualTo("8.8.4.4:443");

        var v6Bytes = new byte[16];
        v6Bytes[0] = 0x20;
        v6Bytes[1] = 0x01;
        v6Bytes[2] = 0x48;
        v6Bytes[3] = 0x60;
        v6Bytes[15] = 0x88;
        var v6Endpoint = WindowsWfpNetEventMonitor.FormatRemoteEndpoint(
            WindowsWfpNetEventMonitor.FwpIpVersionV6,
            v6Bytes,
            80,
            WindowsWfpNetEventMonitor.FwpmNetEventFlagRemoteAddrSet | WindowsWfpNetEventMonitor.FwpmNetEventFlagRemotePortSet);
        await Assert.That(v6Endpoint).IsEqualTo("[2001:4860::88]:80");

        await Assert.That(WindowsWfpNetEventMonitor.BuildHitTarget("curl.exe", v4Endpoint))
            .IsEqualTo("curl.exe → 8.8.4.4:443");
    }

    [Test]
    public async Task WfpDropRateLimiter_DeduplicatesWithinCooldownAndAllowsAfter()
    {
        var limiter = new WfpDropRateLimiter(TimeSpan.FromSeconds(10));
        var t0 = new DateTimeOffset(2026, 12, 31, 6, 0, 0, TimeSpan.Zero);

        await Assert.That(limiter.TryAccept("curl.exe|8.8.4.4:443", t0)).IsTrue();
        await Assert.That(limiter.TryAccept("curl.exe|8.8.4.4:443", t0.AddSeconds(5))).IsFalse();
        await Assert.That(limiter.TryAccept("other.exe|8.8.4.4:443", t0.AddSeconds(5))).IsTrue();
        await Assert.That(limiter.TryAccept("curl.exe|8.8.4.4:443", t0.AddSeconds(10))).IsTrue();
    }

    [Test]
    public async Task WfpNetEventToastGracePeriod_SuppressesToastsForFirstFifteenSeconds()
    {
        var start = new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);
        var grace = WindowsWfpNetEventMonitor.DefaultToastGracePeriod;

        await Assert.That(WindowsWfpNetEventMonitor.ShouldShowToast(start, start, grace)).IsFalse();
        await Assert.That(WindowsWfpNetEventMonitor.ShouldShowToast(start, start.AddSeconds(5), grace)).IsFalse();
        await Assert.That(WindowsWfpNetEventMonitor.ShouldShowToast(start, start.AddSeconds(14), grace)).IsFalse();
        await Assert.That(WindowsWfpNetEventMonitor.ShouldShowToast(start, start.AddSeconds(15), grace)).IsTrue();
        await Assert.That(WindowsWfpNetEventMonitor.ShouldShowToast(start, start.AddSeconds(30), grace)).IsTrue();
    }
}
