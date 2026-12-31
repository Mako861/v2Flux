using System.Net.NetworkInformation;
using System.Text.Json.Nodes;
using V2Flux.Core;

namespace V2Flux.Tests;

public class DirectEgressTests
{
    private static readonly byte[] TestKey = Enumerable.Range(1, 16).Select(x => (byte)x).ToArray();

    [Test]
    public async Task RouteMetricsPreferCheaperPhysicalLinkEvenWhenOsBestIsTun()
    {
        var metrics = PhysicalInterfaceDetector.LinuxMetrics([
            "wifi 00000000 0 0003 0 0 55 00000000",
            "wifi 00000000 0 0003 0 0 15 00000000",
            "wifi 00000000 0 0201 0 0 1 00000000",
            "wifi 00000000 0 0000 0 0 2 00000000",
            "wifi 00000000 0 0001 0 0 3 00FFFFFF"
        ]);
        await Assert.That(metrics["wifi"]).IsEqualTo(15u);
        var win = PhysicalInterfaceDetector.WindowsMetrics([
            2, 0,0,0,0,7,4,0,0,0,50,0,0,0,0,
               0,0,0,0,7,2,0,0,0,1,0,0,0,0
        ]);
        await Assert.That(win[7]).IsEqualTo(50u);
        await Assert.That(PhysicalInterfaceDetector.WindowsMetrics([2,0]).Count).IsEqualTo(0);
        NetworkInterfaceCandidate[] links = [
            new("tun0", "", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 999, 1, 0),
            new("eth0", "", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 900, 7, win[7]),
            new("wifi", "Fortune adapter", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 100, 8, metrics["wifi"])
        ];
        await Assert.That(PhysicalInterfaceDetector.SelectBestInterface(links, 1)).IsEqualTo("wifi");
    }

    [Test]
    public async Task SelectBestInterfaceExcludesVirtualAndTunAdapters()
    {
        NetworkInterfaceCandidate[] candidates =
        [
            new("v2flux_tun", "Wintun Userspace Tunnel", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 100_000_000_000, 10),
            new("vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 10_000_000_000, 11),
            new("VMware Network Adapter VMnet8", "VMware Virtual Ethernet", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 12),
            new("docker0", "Docker bridge", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 10_000_000_000, 13),
            new("Tailscale", "Tailscale Tunnel", NetworkInterfaceType.Unknown, OperationalStatus.Up, true, true, 100_000_000_000, 14),
            new("Ethernet NoGW", "Intel I225-V", NetworkInterfaceType.Ethernet, OperationalStatus.Up, false, true, 2_500_000_000, 15),
            new("Wi-Fi", "Intel Wi-Fi 6E AX211", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 1_200_000_000, 16),
        ];

        var selected = PhysicalInterfaceDetector.SelectBestInterface(candidates, osBestInterfaceIndex: 10, tunDeviceName: "v2flux_tun");
        await Assert.That(selected).IsEqualTo("Wi-Fi");
    }

    [Test]
    public async Task SelectBestInterfaceHonorsWindowsBestRouteMetric()
    {
        NetworkInterfaceCandidate[] candidates =
        [
            new("Ethernet", "Realtek PCIe GbE", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 4),
            new("Wi-Fi", "Intel Wi-Fi 6E", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 600_000_000, 7),
        ];

        var selected = PhysicalInterfaceDetector.SelectBestInterface(candidates, osBestInterfaceIndex: 7, tunDeviceName: "v2flux_tun");
        await Assert.That(selected).IsEqualTo("Wi-Fi");
    }

    [Test]
    public async Task SelectBestInterfacePrefersWiredEthernetWhenOsMetricUnavailable()
    {
        NetworkInterfaceCandidate[] candidates =
        [
            new("Wi-Fi", "Intel Wi-Fi 6E", NetworkInterfaceType.Wireless80211, OperationalStatus.Up, true, true, 2_400_000_000, 7),
            new("Ethernet", "Realtek PCIe GbE", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 4),
        ];

        var selected = PhysicalInterfaceDetector.SelectBestInterface(candidates, osBestInterfaceIndex: null, tunDeviceName: "v2flux_tun");
        await Assert.That(selected).IsEqualTo("Ethernet");
    }

    [Test]
    public async Task SelectBestInterfaceReturnsNullWhenOnlyVirtualAdaptersExist()
    {
        NetworkInterfaceCandidate[] candidates =
        [
            new("lo", "Loopback", NetworkInterfaceType.Loopback, OperationalStatus.Up, false, false, 0, 1),
            new("v2flux_tun", "TUN device", NetworkInterfaceType.Tunnel, OperationalStatus.Up, true, true, 0, 2),
            new("docker0", "Docker virtual bridge", NetworkInterfaceType.Ethernet, OperationalStatus.Up, true, true, 1_000_000_000, 3),
        ];

        var selected = PhysicalInterfaceDetector.SelectBestInterface(candidates, osBestInterfaceIndex: 2, tunDeviceName: "v2flux_tun");
        await Assert.That(selected).IsNull();
    }

    [Test]
    public async Task DirectEgressBindsXrayInterfaceAndOmitsProtectListener()
    {
        var source = JsonNode.Parse("""
        {
          "outbounds": [
            {
              "tag": "proxy",
              "protocol": "vless",
              "settings": {"vnext": [{"address": "edge.example.test", "port": 443, "users": [{"id": "11111111-2222-3333-4444-555555555555", "encryption": "none"}]}]},
              "streamSettings": {"network": "tcp", "security": "tls"}
            }
          ]
        }
        """)!.AsObject();

        var adapted = XrayConfigAdapter.Adapt(source, new AdapterOptions(2080, "u0", "p0", 2081, TestKey, "hash", DirectInterface: "Ethernet"));
        var sockopt = adapted.Config["outbounds"]![0]!["streamSettings"]!["sockopt"]!;
        await Assert.That(sockopt["interface"]!.GetValue<string>()).IsEqualTo("Ethernet");
        await Assert.That(sockopt["dialerProxy"]).IsNull();
        if (OperatingSystem.IsLinux())
            await Assert.That(sockopt["mark"]!.GetValue<int>()).IsEqualTo(LinuxEgress.SocketMark);
        await Assert.That(adapted.Config["outbounds"]!.AsArray().Any(x => x?["tag"]?.GetValue<string>() == "v2fl-protect")).IsFalse();
        await Assert.That(adapted.Plan.DirectInterface).IsEqualTo("Ethernet");

        var converted = XrayRuleConverter.Convert(new JsonArray(), adapted.Plan.MainTag, MihomoConfigGenerator.ProxyName);
        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(adapted.Plan, converted));
        await Assert.That(yaml.Contains($"routing-mark: {LinuxEgress.SocketMark}")).IsEqualTo(OperatingSystem.IsLinux());
        await Assert.That(yaml).DoesNotContain("listeners:");
        await Assert.That(yaml).DoesNotContain("v2fl-protect");
        await Assert.That(yaml).DoesNotContain("PROCESS-PATH,");
        await Assert.That(yaml).DoesNotContain("PROCESS-NAME,xray,DIRECT");
        await Assert.That(yaml).Contains("proxies:");
        await Assert.That(yaml).Contains("MATCH,→ Xray");
    }

    [Test]
    public async Task FallbackEgressKeepsTopProcessRulesForXray()
    {
        var source = JsonNode.Parse("""
        {
          "outbounds": [
            {
              "tag": "proxy",
              "protocol": "vless",
              "settings": {"vnext": [{"address": "edge.example.test", "port": 443, "users": [{"id": "11111111-2222-3333-4444-555555555555", "encryption": "none"}]}]},
              "streamSettings": {"network": "tcp", "security": "tls"}
            }
          ]
        }
        """)!.AsObject();

        var adapted = XrayConfigAdapter.Adapt(source, new AdapterOptions(2080, "u0", "p0", 2081, TestKey, "hash", DirectInterface: null));
        var converted = XrayRuleConverter.Convert(new JsonArray(), adapted.Plan.MainTag, MihomoConfigGenerator.ProxyName);
        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(adapted.Plan, converted, XrayProcessPath: "/opt/v2flux/xray"));
        await Assert.That(yaml.Contains($"routing-mark: {LinuxEgress.SocketMark}")).IsEqualTo(OperatingSystem.IsLinux());
        await Assert.That(yaml).Contains("listeners:");
        await Assert.That(yaml).Contains("v2fl-protect");
        await Assert.That(yaml).Contains("PROCESS-PATH,/opt/v2flux/xray,DIRECT");
        await Assert.That(yaml).Contains("PROCESS-NAME,xray,DIRECT");
    }

    [Test]
    public async Task ShouldUseDirectXrayEgressRequiresPrivilegeOnLinux()
    {
        var enabled = new ServiceLib.Models.Configs.Config { V2FluxItem = new ServiceLib.Models.Configs.V2FluxItem { DirectXrayEgress = true } };
        var disabled = new ServiceLib.Models.Configs.Config { V2FluxItem = new ServiceLib.Models.Configs.V2FluxItem { DirectXrayEgress = false } };

        await Assert.That(V2Flux.Integration.ManagedConfigInputs.ShouldUseDirectXrayEgress(enabled, isLinux: true, isPrivileged: false)).IsFalse();
        await Assert.That(V2Flux.Integration.ManagedConfigInputs.ShouldUseDirectXrayEgress(enabled, isLinux: true, isPrivileged: true)).IsTrue();
        await Assert.That(V2Flux.Integration.ManagedConfigInputs.ShouldUseDirectXrayEgress(enabled, isLinux: false, isPrivileged: false)).IsTrue();
        await Assert.That(V2Flux.Integration.ManagedConfigInputs.ShouldUseDirectXrayEgress(disabled, isLinux: false, isPrivileged: true)).IsFalse();
        await Assert.That(V2Flux.Integration.ManagedConfigInputs.ShouldUseDirectXrayEgress(disabled, isLinux: true, isPrivileged: true)).IsFalse();
    }
}
