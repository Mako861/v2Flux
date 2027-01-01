using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

public class KillSwitchTests
{
    private static EgressGuardOptions Options(bool lan = true, bool dhcp = true, string tun = "v2flux_tun")
        => new(tun, "/opt/v2flux/bin/mihomo/mihomo", lan, dhcp);

    [Test]
    public async Task NftablesScriptRequiresMarkedRootSocketsOutsideTunAndLan()
    {
        var script = KillSwitchRuleBuilder.BuildNftablesScript(Options());

        await Assert.That(script).Contains("table inet v2flux");
        await Assert.That(script).Contains("policy drop;");
        await Assert.That(script).Contains("oifname \"lo\" accept");
        await Assert.That(script).Contains("oifname \"v2flux_tun\" accept");
        await Assert.That(script).DoesNotContain("meta skuid 0 accept");
        await Assert.That(script).Contains($"meta skuid 0 meta mark {Core.LinuxEgress.SocketMark} accept");
        await Assert.That(script).Contains("10.0.0.0/8");
        await Assert.That(script).Contains("192.168.0.0/16");
        await Assert.That(script).Contains("ip daddr 255.255.255.255 udp dport { 67, 68 } accept");
        await Assert.That(script).Contains("ip6 daddr ff02::1:2 udp dport { 546, 547 } accept");
        await Assert.That(script).DoesNotContain("\n    udp dport { 67, 68 } accept");
        var v4DnsDrop = script.IndexOf("th dport { 53, 853 } drop", StringComparison.Ordinal);
        var v4LanAccept = script.IndexOf("ip daddr { 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16 } accept", StringComparison.Ordinal);
        await Assert.That(v4DnsDrop).IsGreaterThan(-1);
        await Assert.That(v4DnsDrop).IsLessThan(v4LanAccept);
        await Assert.That(script).Contains("fc00::/7");
    }

    [Test]
    public async Task NftablesScriptRespectsLanAndDhcpFlags()
    {
        var script = KillSwitchRuleBuilder.BuildNftablesScript(Options(lan: false, dhcp: false));

        await Assert.That(script).DoesNotContain("10.0.0.0/8");
        await Assert.That(script).DoesNotContain("udp dport");
        await Assert.That(script).Contains("policy drop;");
    }

    [Test]
    public async Task InterfaceNameCannotInjectAdditionalRules()
    {
        var script = KillSwitchRuleBuilder.BuildNftablesScript(Options(tun: "tun0\"; accept; #"));

        await Assert.That(script).DoesNotContain("accept; #");
        await Assert.That(script).Contains("oifname \"tun0accept\" accept");
    }

    [Test]
    public async Task PfRulesBlockOutboundAndAllowLoopbackRootAndLan()
    {
        var rules = KillSwitchRuleBuilder.BuildPfRules(Options());

        await Assert.That(rules).Contains("block drop out quick all");
        await Assert.That(rules).Contains("pass out quick on lo0 all");
        await Assert.That(rules).Contains("pass out quick user root all");
        await Assert.That(rules).Contains("pass out quick to 192.168.0.0/16 all");
        await Assert.That(rules).Contains("pass out quick proto udp from any port 68 to 255.255.255.255 port 67");
        await Assert.That(rules).Contains("pass out quick proto udp from any port 546 to ff02::1:2 port 547");
        await Assert.That(rules).DoesNotContain("to any port 67");
        var dnsBlockIdx = rules.IndexOf("port { 53, 853 }", StringComparison.Ordinal);
        var lanPassIdx = rules.IndexOf("pass out quick to 10.0.0.0/8 all", StringComparison.Ordinal);
        await Assert.That(dnsBlockIdx).IsGreaterThan(-1);
        await Assert.That(dnsBlockIdx).IsLessThan(lanPassIdx);
    }

    [Test]
    public async Task MacOsPfGuardCheckRequiresFullOutputBeyond200Chars()
    {
        var rules = KillSwitchRuleBuilder.BuildPfRules(Options());

        await Assert.That(rules.Length).IsGreaterThan(200);
        await Assert.That(MacOsPfGuard.HasBlockDropOutRule(rules[..200])).IsFalse();
        await Assert.That(MacOsPfGuard.HasBlockDropOutRule(rules)).IsTrue();
        await Assert.That(MacOsPfGuard.HasBlockDropOutRule("pass out quick on lo0 all\n")).IsFalse();
    }

    [Test]
    public async Task LinuxNftablesGuardWarmSudoCacheNeverSendsPasswordAndCleansTempFile()
    {
        const string secret = "s3cr3t-pw-marker";
        var calls = new List<(string File, string Args, string? Stdin)>();
        string? capturedScriptPath = null;
        UnixFileMode? capturedMode = null;

        var guard = new LinuxNftablesGuard(
            (file, args, stdin, _) =>
            {
                calls.Add((file, args, stdin));
                if (args.Contains("-f ", StringComparison.Ordinal))
                {
                    var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var fIdx = Array.IndexOf(parts, "-f");
                    if (fIdx >= 0 && fIdx + 1 < parts.Length)
                    {
                        capturedScriptPath = parts[fIdx + 1].Trim('"');
                        if (!OperatingSystem.IsWindows() && File.Exists(capturedScriptPath))
                        {
                            capturedMode = File.GetUnixFileMode(capturedScriptPath);
                        }
                    }
                }
                return Task.FromResult(EgressGuardResult.Success("ok"));
            },
            () => secret,
            isPrivileged: false);

        var result = await guard.ArmAsync(Options());

        await Assert.That(result.Ok).IsTrue();
        await Assert.That(result.Message).DoesNotContain(secret);
        await Assert.That(calls.All(c => c.File == FirewallCommand.TrustedSudoPath && c.Args.StartsWith("-n /", StringComparison.Ordinal))).IsTrue();
        await Assert.That(calls.All(c => c.Stdin is null || !c.Stdin.Contains(secret, StringComparison.Ordinal))).IsTrue();
        await Assert.That(capturedScriptPath).IsNotNull();
        await Assert.That(File.Exists(capturedScriptPath!)).IsFalse();
        if (!OperatingSystem.IsWindows())
        {
            await Assert.That(capturedMode).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Test]
    public async Task LinuxNftablesGuardColdSudoCacheFallsBackToSudoKSAndSeparatesScriptFromStdin()
    {
        const string secret = "cold-pw-marker-99";
        var calls = new List<(string File, string Args, string? Stdin)>();
        string? capturedScriptPath = null;
        string? capturedScriptContent = null;

        var guard = new LinuxNftablesGuard(
            (file, args, stdin, _) =>
            {
                calls.Add((file, args, stdin));
                if (args.StartsWith("-n /", StringComparison.Ordinal))
                {
                    return Task.FromResult(EgressGuardResult.Failure("sudo: a password is required"));
                }
                if (args.Contains("-f ", StringComparison.Ordinal))
                {
                    var parts = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var fIdx = Array.IndexOf(parts, "-f");
                    if (fIdx >= 0 && fIdx + 1 < parts.Length)
                    {
                        capturedScriptPath = parts[fIdx + 1].Trim('"');
                        capturedScriptContent = File.ReadAllText(capturedScriptPath);
                    }
                }
                return Task.FromResult(EgressGuardResult.Success("ok"));
            },
            () => secret,
            isPrivileged: false);

        var result = await guard.ArmAsync(Options());

        await Assert.That(result.Ok).IsTrue();
        var fallback = calls.First(c => c.Args.StartsWith("-k -S -p \"\" /", StringComparison.Ordinal) && c.Args.Contains(" -f ", StringComparison.Ordinal));
        await Assert.That(fallback.Stdin).IsEqualTo(secret + "\n");
        await Assert.That(capturedScriptContent).Contains("table inet v2flux");
        await Assert.That(capturedScriptContent!).DoesNotContain(secret);
        await Assert.That(File.Exists(capturedScriptPath!)).IsFalse();
    }

    [Test]
    public async Task LinuxNftablesGuardRedactsPasswordIfEchoedInError()
    {
        const string secret = "echoed-pw-42";
        var guard = new LinuxNftablesGuard(
            (_, args, _, _) =>
            {
                if (args.StartsWith("-n /", StringComparison.Ordinal) && args.Contains(" list ", StringComparison.Ordinal))
                {
                    return Task.FromResult(EgressGuardResult.Failure("sudo: a password is required"));
                }
                return Task.FromResult(EgressGuardResult.Failure($"nft: syntax error near '{secret}'"));
            },
            () => secret,
            isPrivileged: false);

        var result = await guard.ArmAsync(Options());

        await Assert.That(result.Ok).IsFalse();
        await Assert.That(result.Message).DoesNotContain(secret);
        await Assert.That(result.Message).Contains("[REDACTED]");
    }

    [Test]
    public async Task LinuxNftablesGuardDoesNotResetSudoCacheOnNonAuthError()
    {
        var calls = new List<string>();
        var guard = new LinuxNftablesGuard(
            (_, args, _, _) =>
            {
                calls.Add(args);
                return Task.FromResult(EgressGuardResult.Failure("sudo: nft: command not found"));
            },
            () => "pw",
            isPrivileged: false);

        var result = await guard.ArmAsync(Options());

        await Assert.That(result.Ok).IsFalse();
        await Assert.That(calls.All(a => a.StartsWith("-n /", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task LogRedactorMasksFullRootPathAndPluralShortIds()
    {
        var redacted = ServiceLib.V2Flux.LogRedactor.Redact("/root/a/b/c shortids=deadbeef");
        await Assert.That(redacted).DoesNotContain("/root/a/b/c");
        await Assert.That(redacted).DoesNotContain("/b/c");
        await Assert.That(redacted).DoesNotContain("deadbeef");
    }

    [Test]
    public async Task FirewallCommandSetsCLocale()
    {
        if (OperatingSystem.IsWindows()) return;
        var res = await FirewallCommand.RunAsync("/bin/sh", "-c \"printf '%s' \\\"$LC_ALL\\\"\"");
        await Assert.That(res.Ok).IsTrue();
        await Assert.That(res.Message).IsEqualTo("C");
    }

    [Test]
    public async Task FactorySelectsPlatformGuard()
    {
        var guard = EgressGuardFactory.Create();
        if (OperatingSystem.IsLinux())
        {
            await Assert.That(guard).IsTypeOf<LinuxNftablesGuard>();
            await Assert.That(guard.PlatformName).IsEqualTo("linux/nftables");
        }
        else if (OperatingSystem.IsWindows())
        {
            await Assert.That(guard).IsTypeOf<WindowsWfpGuard>();
        }
        else if (OperatingSystem.IsMacOS())
        {
            await Assert.That(guard).IsTypeOf<MacOsPfGuard>();
        }
    }

    [Test]
    public async Task WfpActionsAreTerminatingAndPermitsOutrankTheBlock()
    {
        await Assert.That(WfpConstant<uint>("FwpActionFlagTerminating")).IsEqualTo(0x1000u);
        await Assert.That(WfpConstant<uint>("FwpActionBlock")).IsEqualTo(0x1001u);
        await Assert.That(WfpConstant<uint>("FwpActionPermit")).IsEqualTo(0x1002u);

        var permit = WfpConstant<byte>("PermitWeight");
        var lanDnsBlock = WfpConstant<byte>("LanDnsBlockWeight");
        var lanPermit = WfpConstant<byte>("LanPermitWeight");
        var block = WfpConstant<byte>("BlockWeight");
        await Assert.That(block < lanPermit && lanPermit < lanDnsBlock && lanDnsBlock < permit && permit <= 15).IsTrue();
    }

    [Test]
    public async Task WfpInteropMatchesWindowsAbiForCurrentPointerSize()
    {
        var is64Bit = IntPtr.Size == 8;
        var session = WfpStruct("FwpmSession0");
        await Assert.That(Marshal.SizeOf(session)).IsEqualTo(is64Bit ? 72 : 48);
        await Assert.That(Marshal.OffsetOf(session, "sid").ToInt32()).IsEqualTo(is64Bit ? 48 : 36);
        await Assert.That(Marshal.OffsetOf(session, "username").ToInt32()).IsEqualTo(is64Bit ? 56 : 40);
        await Assert.That(session.GetField("username")!.FieldType == typeof(IntPtr)).IsTrue();
        await Assert.That(Marshal.OffsetOf(session, "kernelMode").ToInt32()).IsEqualTo(is64Bit ? 64 : 44);
        await Assert.That(session.GetField("kernelMode")!.GetCustomAttribute<MarshalAsAttribute>()!.Value)
            .IsEqualTo(UnmanagedType.Bool);

        await Assert.That(Marshal.SizeOf(WfpStruct("FwpmSubLayer0"))).IsEqualTo(is64Bit ? 72 : 44);
        await Assert.That(Marshal.SizeOf(WfpStruct("FwpmAction0"))).IsEqualTo(20);
        await Assert.That(Marshal.SizeOf(WfpStruct("FwpmFilterCondition0"))).IsEqualTo(is64Bit ? 40 : 28);
        var filter = WfpStruct("FwpmFilter0");
        await Assert.That(Marshal.SizeOf(filter)).IsEqualTo(is64Bit ? 200 : 152);
        await Assert.That(Marshal.OffsetOf(filter, "context").ToInt32()).IsEqualTo(is64Bit ? 152 : 112);
        await Assert.That(Marshal.OffsetOf(filter, "filterId").ToInt32()).IsEqualTo(is64Bit ? 176 : 136);
    }

    [Test]
    public async Task WfpDhcpPermitsUseUdpAndFamilySpecificPortsAndDestinations()
    {
        // Inspect the same managed rules that Arm uses, without loading a Windows DLL.
        var permits = WfpDhcpPermits(Options());
        var v4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        var v6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        (Guid Layer, string Address, byte Prefix, ushort Port)[] expected =
        [
            (v4, "255.255.255.255", 32, 67),
            (v4, "255.255.255.255", 32, 68),
            (v6, "ff02::1:2", 128, 546),
            (v6, "ff02::1:2", 128, 547),
        ];
        await Assert.That(permits.Length).IsEqualTo(expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            var rule = (ITuple)permits.GetValue(i)!;
            await Assert.That((Guid)rule[0]!).IsEqualTo(expected[i].Layer);
            await Assert.That((string)rule[1]!).IsEqualTo(expected[i].Address);
            await Assert.That((byte)rule[2]!).IsEqualTo(expected[i].Prefix);

            var conditions = (Array)rule[3]!;
            await Assert.That(conditions.Length).IsEqualTo(2);
            await AssertWfpCondition(conditions.GetValue(0)!, new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7"), 1, 17);
            await AssertWfpCondition(conditions.GetValue(1)!, new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b"), 2, expected[i].Port);
        }
    }

    [Test]
    public async Task WfpDhcpPermitsIgnoreAllowLanAndRequireDhcpFlag()
    {
        await Assert.That(WfpDhcpPermits(Options(dhcp: false)).Length).IsEqualTo(0);
        await Assert.That(WfpDhcpPermits(Options(lan: false, dhcp: true)).Length).IsEqualTo(4);
    }

    private static Array WfpDhcpPermits(EgressGuardOptions options)
        => (Array)typeof(WindowsWfpGuard).GetMethod("BuildDhcpPermits", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [options])!;

    private static T WfpConstant<T>(string name)
        => (T)typeof(WindowsWfpGuard).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetRawConstantValue()!;

    private static Type WfpStruct(string name) => typeof(WindowsWfpGuard).GetNestedType(name, BindingFlags.NonPublic)!;

    private static T WfpField<T>(object instance, string name) => (T)instance.GetType().GetField(name)!.GetValue(instance)!;

    private static async Task AssertWfpCondition(object condition, Guid key, uint type, long value)
    {
        await Assert.That(WfpField<Guid>(condition, "fieldKey")).IsEqualTo(key);
        await Assert.That(WfpField<uint>(condition, "matchType")).IsEqualTo(0u);
        var conditionValue = WfpField<object>(condition, "conditionValue");
        await Assert.That(WfpField<uint>(conditionValue, "type")).IsEqualTo(type);
        await Assert.That(WfpField<IntPtr>(conditionValue, "value").ToInt64()).IsEqualTo(value);
    }

    [Test]
    public async Task WfpGuardRefusesToArmOutsideWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var result = await new WindowsWfpGuard().ArmAsync(Options());
        await Assert.That(result.Ok).IsFalse();
        await Assert.That(result.Message).Contains("Windows");
    }

    [Test]
    public async Task PfRulesPermitBeforeTheQuickCatchAll()
    {
        var rules = KillSwitchRuleBuilder.BuildPfRules(Options());
        var lines = rules.Split('\n').Where(l => l.Trim().Length > 0).ToList();

        var blockIndex = lines.FindIndex(l => l.Trim().StartsWith("block drop out quick all", StringComparison.Ordinal));
        var lastPassIndex = lines.FindLastIndex(l => l.Trim().StartsWith("pass out quick", StringComparison.Ordinal));
        await Assert.That(blockIndex).IsGreaterThan(lastPassIndex);
    }

    [Test]
    public async Task PfAnchorIsReachableFromStockMacOsRuleset()
    {
        var anchor = KillSwitchRuleBuilder.PfAnchor;
        const string mainRules = """
            scrub-anchor "com.apple/*" all fragment reassemble
            nat-anchor "com.apple/*" all
            rdr-anchor "com.apple/*" all
            dummynet-anchor "com.apple/*" all
            anchor "com.apple/*" all
            load anchor "com.apple" from "/etc/pf.anchors/com.apple"
            """;
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(anchor, mainRules)).IsTrue();
    }

    [Test]
    public async Task OldRootLevelPfAnchorIsNotReachable()
    {
        const string mainRules = "anchor \"com.apple/*\" all";
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable("v2flux", mainRules)).IsFalse();
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, mainRules)).IsTrue();
    }

    [Test]
    public async Task PfAnchorReachabilityFailsWhenAQuickPassPrecedesTheAnchor()
    {
        const string mainRules = """
            pass out quick all
            anchor "com.apple/*" all
            """;
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, mainRules)).IsFalse();
    }

    [Test]
    public async Task PfAnchorReachabilityFailsWithoutAnyAnchorReference()
    {
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, "")).IsFalse();
        await Assert.That(KillSwitchRuleBuilder.IsPfAnchorReachable(KillSwitchRuleBuilder.PfAnchor, "pass out all")).IsFalse();
    }

    [Test]
    [NotInParallel]
    public async Task GuardCoordinatorPassesKillSwitchAllowLanSetting()
    {
        var oldConfig = ServiceLib.Handler.Data.ConfigState.Instance.Current;
        try
        {
            var config = new ServiceLib.Models.Configs.Config
            {
                V2FluxItem = new ServiceLib.Models.Configs.V2FluxItem { KillSwitchEnabled = true }
            };
            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(config);
            var guard = new CapturingGuard();
            var coordinator = new GuardCoordinator(guard, () => { }, () => Task.CompletedTask);

            await coordinator.ArmTransitionGuardAsync();
            await Assert.That(guard.LastOptions?.AllowLan).IsTrue();

            await coordinator.DisarmHardKillSwitchAsync();
            config.V2FluxItem.KillSwitchAllowLan = false;
            await coordinator.ArmTransitionGuardAsync();
            await Assert.That(guard.LastOptions?.AllowLan).IsFalse();
        }
        finally
        {
            ServiceLib.Handler.Data.ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    private sealed class CapturingGuard : IEgressGuard
    {
        public EgressGuardOptions? LastOptions { get; private set; }
        public bool IsArmed { get; private set; }
        public string PlatformName => "fake";
        public Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
        {
            LastOptions = options;
            IsArmed = true;
            return Task.FromResult(EgressGuardResult.Success("armed"));
        }
        public Task<EgressGuardResult> DisarmAsync()
        {
            IsArmed = false;
            return Task.FromResult(EgressGuardResult.Success("disarmed"));
        }
        public Task<EgressGuardResult> RecoverStaleAsync() => DisarmAsync();
    }
}
