using ServiceLib.Models.Configs;
using ServiceLib.V2Flux;
using ServiceLib.ViewModels;

namespace V2Flux.Tests;

public class WaveBUiHelpersTests
{
    [Test]
    public async Task HideHomeTrafficDefaultsToFalse()
    {
        var item = new V2FluxItem();
        await Assert.That(item.HideHomeTraffic).IsFalse();
    }

    [Test]
    public async Task KillSwitchTooltipHasNoSoftModeMention()
    {
        await Assert.That(StatusBarViewModel.KillSwitchTooltipText.Contains("soft", StringComparison.OrdinalIgnoreCase))
            .IsFalse();
    }

    [Test]
    public async Task ExtractLeadingFlagParsesOnlyLeadingRegionalIndicatorFlags()
    {
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🇳🇱 NL-01")).IsEqualTo("🇳🇱");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("  🇩🇪 Frankfurt")).IsEqualTo("🇩🇪");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🇯🇵Tokyo")).IsEqualTo("🇯🇵");

        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("NL-01")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🚀 Fast NL")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("Germany 🇩🇪")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("   ")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag(null)).IsEqualTo("?");
    }

    [Test]
    public async Task ExtractCountryCodeAndStripLeadingFlagHandleAdjacentEmoji()
    {
        const string sample = "\uD83C\uDDF8\uD83C\uDDEA\uD83E\uDD96\u0428\u0432\u0435\u0446\u0438\u044F \u21162-XHTTP";
        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode(sample)).IsEqualTo("SE");
        await Assert.That(V2FluxDisplayHelpers.StripLeadingFlag(sample)).IsEqualTo("\uD83E\uDD96Швеция №2-XHTTP");

        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("  🇩🇪 Germany")).IsEqualTo("DE");
        await Assert.That(V2FluxDisplayHelpers.StripLeadingFlag("  🇩🇪 Germany")).IsEqualTo("Germany");

        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("NL-01")).IsNull();
        await Assert.That(V2FluxDisplayHelpers.StripLeadingFlag("NL-01")).IsEqualTo("NL-01");
        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("🚀 Fast")).IsNull();
        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode(null)).IsNull();
    }

    [Test]
    public async Task ManagedSpeedtestExtractsEndpointAndGeneratesBatchedXrayConfig()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"v2f-spd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var cfgPath = Path.Combine(tempDir, "profile1.json");
            await File.WriteAllTextAsync(cfgPath, """
                {
                  "outbounds": [
                    {
                      "tag": "proxy",
                      "protocol": "vless",
                      "settings": {
                        "vnext": [{ "address": "se2.example.com", "port": 8443, "users": [{ "id": "abc" }] }]
                      },
                      "streamSettings": {
                        "network": "xhttp",
                        "sockopt": { "dialerProxy": "relay" }
                      }
                    },
                    { "tag": "relay", "protocol": "socks", "settings": { "servers": [{ "address": "1.2.3.4", "port": 1080 }] } },
                    { "tag": "direct", "protocol": "freedom" }
                  ]
                }
                """);

            var profile = new ServiceLib.Models.Entities.ProfileItem
            {
                IndexId = "p1",
                Address = cfgPath,
                ConfigType = ServiceLib.Enums.EConfigType.Custom,
                IsV2FluxManaged = true
            };

            var ok = V2FluxManagedSpeedtest.TryExtractEndpoint(profile, out var addr, out var port);
            await Assert.That(ok).IsTrue();
            await Assert.That(addr).IsEqualTo("se2.example.com");
            await Assert.That(port).IsEqualTo(8443);

            var item = new ServiceLib.Models.Dto.ServerTestItem
            {
                IndexId = "p1",
                Profile = profile,
                ConfigType = profile.ConfigType
            };
            var outPath = Path.Combine(tempDir, "batch.json");
            var res = V2FluxManagedSpeedtest.GenerateBatchedXrayConfig([item], outPath);
            await Assert.That(res.Success).IsTrue();
            await Assert.That(item.AllowTest).IsTrue();
            await Assert.That(item.Port).IsGreaterThan(0);

            var json = await File.ReadAllTextAsync(outPath);
            await Assert.That(json.Contains("\"p0_proxy\"", StringComparison.Ordinal)).IsTrue();
            await Assert.That(json.Contains("\"dialerProxy\":\"p0_relay\"", StringComparison.Ordinal)).IsTrue();
            await Assert.That(json.Contains("\"protocol\":\"mixed\"", StringComparison.Ordinal)).IsTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
