using System.Text.Json.Nodes;
using ServiceLib.Models.Configs;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class TunDnsModeTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ManagedIpv6RequiresExplicitOptIn(bool enableIpv6)
    {
        var item = new TunModeItem();
        await Assert.That(item.EnableIPv6Address).IsFalse();
        item.EnableIPv6Address = enableIpv6;
        var tun = ManagedConfigInputs.BuildTunSettings(item);
        var yaml = Generate(tun);
        var value = enableIpv6 ? "true" : "false";

        await Assert.That(tun.IPv6).IsEqualTo(enableIpv6);
        await Assert.That(yaml).Contains($"\nipv6: {value}");
        await Assert.That(yaml).Contains($"\n  ipv6: {value}");
    }

    [Test]
    public async Task DefaultLeavesTunDnsModeUnsetAndKeepsFakeIp()
    {
        var yaml = Generate(new TunSettings());

        await Assert.That(yaml).DoesNotContain("dns-mode:");
        await Assert.That(yaml).Contains("enhanced-mode: fake-ip");
    }

    [Test]
    [Arguments("disabled")]
    [Arguments("native")]
    [Arguments("hijack")]
    public async Task UiDnsModesArePassedToTunDnsMode(string mode)
    {
        var yaml = Generate(new TunSettings(TunDnsMode: mode));

        await Assert.That(yaml).Contains($"  dns-mode: '{mode}'");
        await Assert.That(yaml).Contains("enhanced-mode: fake-ip");
    }

    [Test]
    public async Task LegacyRedirHostControlsEnhancedModeNotTunDnsMode()
    {
        var yaml = Generate(new TunSettings(DnsMode: "redir-host"));

        await Assert.That(yaml).Contains("enhanced-mode: redir-host");
        await Assert.That(yaml).DoesNotContain("dns-mode:");
    }

    [Test]
    public async Task InvalidTunDnsModeIsRejected()
    {
        await Assert.That(() => Generate(new TunSettings(TunDnsMode: "bogus"))).Throws<ArgumentException>();
    }

    [Test]
    [Arguments(null)]
    [Arguments("Default")]
    [Arguments("disabled")]
    [Arguments("native")]
    [Arguments("hijack")]
    [Arguments("redir-host")]
    public async Task BuildTunSettingsForcesDnsLeakSafeEnvelope(string? uiMode)
    {
        // Legacy values must not reopen a leak path: auto-route + strict-route
        // + dns-mode hijack are mandatory, route exclusions are ignored.
        var tun = ManagedConfigInputs.BuildTunSettings(new TunModeItem
        {
            DnsMode = uiMode,
            AutoRoute = false,
            StrictRoute = false,
            RouteExcludeAddress = ["192.168.0.0/16", "10.0.0.0/8"],
        });

        await Assert.That(tun.TunDnsMode).IsEqualTo("hijack");
        await Assert.That(tun.AutoRoute).IsTrue();
        await Assert.That(tun.StrictRoute).IsTrue();
        await Assert.That(tun.RouteExcludeAddress).IsNull();
        await Assert.That(tun.DnsMode).IsEqualTo(uiMode == "redir-host" ? "redir-host" : "fake-ip");
    }

    [Test]
    public async Task GeneratedManagedConfigHasNoDnsDirectBypass()
    {
        var tun = ManagedConfigInputs.BuildTunSettings(new TunModeItem
        {
            DnsMode = "disabled",
            AutoRoute = false,
            StrictRoute = false,
            RouteExcludeAddress = ["192.168.0.0/16"],
        });
        var yaml = Generate(tun);

        await Assert.That(yaml).Contains("  dns-mode: 'hijack'");
        await Assert.That(yaml).Contains("  auto-route: true");
        await Assert.That(yaml).Contains("  strict-route: true");
        await Assert.That(yaml).Contains("  dns-hijack:");
        await Assert.That(yaml).Contains("    - 'any:53'");
        await Assert.That(yaml).Contains("    - 'tcp://any:53'");
        await Assert.That(yaml).Contains("enhanced-mode: fake-ip");
        await Assert.That(yaml).DoesNotContain("route-exclude-address");
        // No unconditional DIRECT rules for DNS resolvers or DoT (port 853).
        await Assert.That(yaml).DoesNotContain("(DST-PORT,53)),DIRECT");
        await Assert.That(yaml).DoesNotContain("(DST-PORT,853)),DIRECT");
        await Assert.That(yaml).DoesNotContain("1.1.1.1/32,no-resolve");
    }

    [Test]
    public async Task DefaultsUseSystemStackAndDirectDnsForDirectRules()
    {
        var settings = new TunSettings();
        await Assert.That(settings.Stack).IsEqualTo("system");
        await Assert.That(settings.Mtu).IsEqualTo(1500);
        await Assert.That(settings.UdpTimeoutSeconds).IsEqualTo(60);
        await Assert.That(settings.EndpointIndependentNat).IsFalse();
        await Assert.That(settings.DirectDnsForDirectRules).IsTrue();

        var built = ManagedConfigInputs.BuildTunSettings(new TunModeItem());
        await Assert.That(built.Stack).IsEqualTo("system");
        await Assert.That(built.Mtu).IsEqualTo(1500);
        await Assert.That(built.UdpTimeoutSeconds).IsEqualTo(60);
        await Assert.That(built.EndpointIndependentNat).IsFalse();
        await Assert.That(built.DirectDnsForDirectRules).IsTrue();

        var directYaml = Generate(built);
        await Assert.That(directYaml).Contains("stack: 'system'");
        await Assert.That(directYaml).Contains("mtu: 1500");
        await Assert.That(directYaml).Contains("udp-timeout: 60");
        await Assert.That(directYaml).DoesNotContain("endpoint-independent-nat");
        await Assert.That(directYaml).Contains("find-process-mode: strict");
        await Assert.That(directYaml).Contains("direct-nameserver-follow-policy: false");
        await Assert.That(directYaml).Contains("    - 'system'");
        await Assert.That(directYaml).Contains("    - 'https://1.1.1.1/dns-query'");
        await Assert.That(directYaml).Contains("    - 'https://8.8.8.8/dns-query'");
        foreach (var filter in new[]
        {
            "'+.discord.media'",
            "'+.vivox.com'",
            "'+.stun.*.*'",
            "'+.stun.*.*.*'",
            "'+.stun.*.*.*.*'",
            "'stun.*.*'",
            "'stun.*.*.*'",
            "'+.pool.ntp.org'",
            "'time.windows.com'",
            "'time.cloudflare.com'",
            "'engage.cloudflareclient.com'",
            "'+.argotunnel.com'",
            "'+.tailscale.com'",
            "'+.ts.net'",
            "'+.msftconnecttest.com'",
            "'+.msftncsi.com'",
            "'connectivitycheck.gstatic.com'",
            "'captive.apple.com'",
        })
        {
            await Assert.That(directYaml).Contains($"    - {filter}");
        }

        var proxied = ManagedConfigInputs.BuildTunSettings(new TunModeItem(), new V2FluxItem { DirectDnsForDirectRules = false });
        var proxiedYaml = Generate(proxied);
        await Assert.That(proxiedYaml).Contains("direct-nameserver-follow-policy: true");
        await Assert.That(proxiedYaml).DoesNotContain("    - 'system'");
        await Assert.That(ManagedConfigInputs.TunFingerprint(built))
            .IsNotEqualTo(ManagedConfigInputs.TunFingerprint(proxied));
        await Assert.That(ManagedConfigInputs.TunFingerprint(built))
            .IsNotEqualTo(ManagedConfigInputs.TunFingerprint(built with { UdpTimeoutSeconds = 120 }));
    }

    [Test]
    public async Task EndpointIndependentNatEmitsYamlFlagAndChangesFingerprint()
    {
        var defaultTun = ManagedConfigInputs.BuildTunSettings(new TunModeItem(), new V2FluxItem());
        var fullNatTun = ManagedConfigInputs.BuildTunSettings(new TunModeItem(), new V2FluxItem { EndpointIndependentNat = true });

        await Assert.That(fullNatTun.EndpointIndependentNat).IsTrue();
        await Assert.That(Generate(defaultTun)).DoesNotContain("endpoint-independent-nat");
        await Assert.That(Generate(fullNatTun)).Contains("  endpoint-independent-nat: true");
        await Assert.That(ManagedConfigInputs.TunFingerprint(defaultTun))
            .IsNotEqualTo(ManagedConfigInputs.TunFingerprint(fullNatTun));
    }

    private static string Generate(TunSettings tun)
        => MihomoConfigGenerator.Generate(new(Plan(), ConvertRules("[]"), Tun: tun));

    private static BridgePlan Plan()
        => XrayConfigAdapter.Adapt(JsonNode.Parse("""{"outbounds":[{"protocol":"vless","tag":"remote"}]}""")!.AsObject(),
            new AdapterOptions(2080, "bridge-user", "bridge-pass", 2081, Enumerable.Range(1, 16).Select(x => (byte)x).ToArray(), "hash")).Plan;

    private static ConvertedRules ConvertRules(string json)
        => XrayRuleConverter.Convert(JsonNode.Parse(json)!.AsArray(), "remote", MihomoConfigGenerator.ProxyName);
}
