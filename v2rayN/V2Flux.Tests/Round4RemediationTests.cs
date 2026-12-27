using System.Text.Json.Nodes;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using V2Flux.Core;
using V2Flux.Integration;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

[NotInParallel]
public class Round4RemediationTests
{
    [Test]
    public async Task SecondaryOutboundsReceiveDirectInterfaceOrProtectProxyWhileSkippingBlackholeAndDns()
    {
        var source = JsonNode.Parse("""
        {
          "outbounds": [
            {"tag": "proxy", "protocol": "vless"},
            {"tag": "backup", "protocol": "trojan"},
            {"tag": "direct", "protocol": "freedom"},
            {"tag": "block", "protocol": "blackhole"},
            {"tag": "dns-out", "protocol": "dns"}
          ],
          "observatory": {"subjectSelector": ["proxy", "backup"]}
        }
        """)!.AsObject();

        var key = new byte[16];
        var directAdapted = XrayConfigAdapter.Adapt(source, new AdapterOptions(2080, "u", "p", 2081, key, "h1", DirectInterface: "eth0"));
        var directOutbounds = directAdapted.Config["outbounds"]!.AsArray().OfType<JsonObject>().ToDictionary(o => o["tag"]!.GetValue<string>());
        await Assert.That(directOutbounds["proxy"]["streamSettings"]!["sockopt"]!["interface"]!.GetValue<string>()).IsEqualTo("eth0");
        await Assert.That(directOutbounds["backup"]["streamSettings"]!["sockopt"]!["interface"]!.GetValue<string>()).IsEqualTo("eth0");
        await Assert.That(directOutbounds["direct"]["streamSettings"]!["sockopt"]!["interface"]!.GetValue<string>()).IsEqualTo("eth0");
        await Assert.That(directOutbounds["block"]["streamSettings"]).IsNull();
        await Assert.That(directOutbounds["dns-out"]["streamSettings"]).IsNull();
        await Assert.That(directAdapted.Config.ContainsKey("observatory")).IsTrue();

        var protectAdapted = XrayConfigAdapter.Adapt(source, new AdapterOptions(2080, "u", "p", 2081, key, "h2"));
        var protectOutbounds = protectAdapted.Config["outbounds"]!.AsArray().OfType<JsonObject>().ToDictionary(o => o["tag"]!.GetValue<string>());
        await Assert.That(protectOutbounds["proxy"]["streamSettings"]!["sockopt"]!["dialerProxy"]!.GetValue<string>()).IsEqualTo("v2fl-protect");
        await Assert.That(protectOutbounds["backup"]["streamSettings"]!["sockopt"]!["dialerProxy"]!.GetValue<string>()).IsEqualTo("v2fl-protect");
        await Assert.That(protectOutbounds["direct"]["streamSettings"]!["sockopt"]!["dialerProxy"]!.GetValue<string>()).IsEqualTo("v2fl-protect");
        await Assert.That(protectOutbounds["block"]["streamSettings"]).IsNull();
        await Assert.That(protectOutbounds["dns-out"]["streamSettings"]).IsNull();
    }

    [Test]
    public async Task ArchiveAndViewMaskShortIdsPskAndUuidConsistentlyAndArchiveMasksIpsAndDomains()
    {
        const string xrayJson = """
        {
          "outbounds": [{
            "settings": {
              "vnext": [{"address": "edge.secret.example", "port": 443, "users": [{"id": "11111111-2222-3333-4444-555555555555"}]}]
            },
            "streamSettings": {
              "realitySettings": {"shortIds": ["01020304", "deadbeef"], "shortId": "abcd1234", "publicKey": "pub-secret", "serverName": "sni.secret.example"}
            }
          }],
          "dns": {"servers": ["8.8.8.8", "127.0.0.1"]}
        }
        """;

        var archived = ConfigArchiveService.SanitizeArchiveContent("config", xrayJson);
        await Assert.That(archived).DoesNotContain("01020304");
        await Assert.That(archived).DoesNotContain("deadbeef");
        await Assert.That(archived).DoesNotContain("abcd1234");
        await Assert.That(archived).DoesNotContain("pub-secret");
        await Assert.That(archived).DoesNotContain("11111111-2222-3333-4444-555555555555");
        await Assert.That(archived).DoesNotContain("edge.secret.example");
        await Assert.That(archived).DoesNotContain("sni.secret.example");
        await Assert.That(archived).DoesNotContain("8.8.8.8");
        await Assert.That(archived).Contains("127.0.0.1");

        var viewed = ConfigSecretMasker.MaskJsonForView(xrayJson)!;
        await Assert.That(viewed).DoesNotContain("01020304");
        await Assert.That(viewed).DoesNotContain("deadbeef");
        await Assert.That(viewed).DoesNotContain("abcd1234");
        await Assert.That(viewed).DoesNotContain("pub-secret");
        await Assert.That(viewed).DoesNotContain("11111111-2222-3333-4444-555555555555");

        const string mihomoYaml = """
        short-ids: 'abcd1234'
        shortids: 'ef567890'
        psk: 'my-psk'
        proxies:
          - name: bridge
            server: '127.0.0.1'
          - name: remote
            server: 'node.secret.example'
        dns:
          nameserver:
            - 'https://1.1.1.1/dns-query'
        """;
        var archivedYaml = ConfigArchiveService.SanitizeArchiveContent("configPre", mihomoYaml);
        await Assert.That(archivedYaml).DoesNotContain("abcd1234");
        await Assert.That(archivedYaml).DoesNotContain("ef567890");
        await Assert.That(archivedYaml).DoesNotContain("my-psk");
        await Assert.That(archivedYaml).DoesNotContain("node.secret.example");
        await Assert.That(archivedYaml).DoesNotContain("1.1.1.1");
        await Assert.That(archivedYaml).Contains("127.0.0.1");
    }

    [Test]
    public async Task LegacyArchiveIsReSanitizedWhenReadmeIsOutdated()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-arch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var oldJson = Path.Combine(dir, "config-20261201-000000-000-abcd1234.json");
            var oldYaml = Path.Combine(dir, "latest-configPre.yaml");
            await File.WriteAllTextAsync(Path.Combine(dir, "README.txt"), "old readme");
            await File.WriteAllTextAsync(oldJson, """{"outbounds":[{"settings":{"vnext":[{"address":"leak.example","users":[{"id":"11111111-2222-3333-4444-555555555555"}]}]},"streamSettings":{"realitySettings":{"shortIds":["cafe1234"]}}}]}""");
            await File.WriteAllTextAsync(oldYaml, "server: 'leak-yaml.example'\nnameserver:\n  - 'https://8.8.4.4/dns-query'\n");

            ConfigArchiveService.EnsureArchiveSanitized(dir);

            var cleanJson = await File.ReadAllTextAsync(oldJson);
            var cleanYaml = await File.ReadAllTextAsync(oldYaml);
            await Assert.That(cleanJson).DoesNotContain("leak.example").And.DoesNotContain("cafe1234");
            await Assert.That(cleanYaml).DoesNotContain("leak-yaml.example").And.DoesNotContain("8.8.4.4");
            if (!OperatingSystem.IsWindows())
            {
                await Assert.That(File.GetUnixFileMode(oldJson)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await Assert.That(File.GetUnixFileMode(oldYaml)).IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task GuardCoordinatorHandlesStartFailedForArmedTransitionGuard()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            var config = new Config { V2FluxItem = new V2FluxItem { KillSwitchEnabled = true } };
            ConfigState.Instance.SetCurrent(config);
            var guard = new FakeGuard();
            var coordinator = new GuardCoordinator(guard, () => { }, () => Task.CompletedTask);

            var armed = await coordinator.ArmTransitionGuardAsync();
            await Assert.That(armed.Success).IsTrue();
            await Assert.That(guard.IsArmed).IsTrue();

            var cleared = false;
            await coordinator.OnCoreFailedAsync("start-failed", () => cleared = true);
            await Assert.That(cleared).IsTrue();
            await Assert.That(guard.IsArmed).IsTrue();
            await Assert.That(guard.DisarmCalls).IsEqualTo(0);

            // If Kill Switch was disabled in settings, start-failed cleans up the armed transition guard.
            config.V2FluxItem.KillSwitchEnabled = false;
            await coordinator.OnCoreFailedAsync("start-failed", () => { });
            await Assert.That(guard.IsArmed).IsFalse();
            await Assert.That(guard.DisarmCalls).IsEqualTo(1);

            // A start failure must reconcile a guard armed before the setting was disabled.
            config.V2FluxItem.KillSwitchEnabled = true;
            await coordinator.ArmTransitionGuardAsync();
            config.V2FluxItem.KillSwitchEnabled = false;
            await coordinator.OnCoreFailedAsync("start-failed", () => { });
            await Assert.That(guard.IsArmed).IsFalse();
            await Assert.That(guard.DisarmCalls).IsEqualTo(2);
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    private sealed class FakeGuard : IEgressGuard
    {
        public bool IsArmed { get; private set; }
        public int DisarmCalls { get; private set; }
        public string PlatformName => "fake";
        public Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
        {
            IsArmed = true;
            return Task.FromResult(EgressGuardResult.Success("armed"));
        }
        public Task<EgressGuardResult> DisarmAsync()
        {
            DisarmCalls++;
            IsArmed = false;
            return Task.FromResult(EgressGuardResult.Success("disarmed"));
        }
        public Task<EgressGuardResult> RecoverStaleAsync() => DisarmAsync();
    }
}
