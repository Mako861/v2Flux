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
    public async Task ExtractLeadingFlagFindsFirstRegionalIndicatorFlagAnywhere()
    {
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🇳🇱 NL-01")).IsEqualTo("🇳🇱");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("  🇩🇪 Frankfurt")).IsEqualTo("🇩🇪");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🇯🇵Tokyo")).IsEqualTo("🇯🇵");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("Germany 🇩🇪")).IsEqualTo("🇩🇪");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🚀 🇳🇱 NL-01")).IsEqualTo("🇳🇱");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("Fast 🇩🇪 → 🇳🇱")).IsEqualTo("🇩🇪");

        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("NL-01")).IsEqualTo("?");
        await Assert.That(V2FluxDisplayHelpers.ExtractLeadingFlag("🚀 Fast NL")).IsEqualTo("?");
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

        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("Germany 🇩🇪")).IsEqualTo("DE");
        await Assert.That(V2FluxDisplayHelpers.StripLeadingFlag("Germany 🇩🇪")).IsEqualTo("Germany");

        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("🚀 🇳🇱 NL-01")).IsEqualTo("NL");
        await Assert.That(V2FluxDisplayHelpers.StripLeadingFlag("🚀 🇳🇱 NL-01")).IsEqualTo("🚀 NL-01");

        await Assert.That(V2FluxDisplayHelpers.ExtractCountryCode("Fast 🇩🇪 → 🇳🇱")).IsEqualTo("DE");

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

    [Test]
    public async Task ShareHelperBuildsVlessRealityUriFromFlatAndLegacyJson()
    {
        const string flatJson = """
            {
              "outbounds": [
                {
                  "tag": "proxy",
                  "protocol": "vless",
                  "settings": {
                    "address": "nl.example.com",
                    "port": 443,
                    "id": "11111111-2222-3333-4444-555555555555",
                    "flow": "xtls-rprx-vision",
                    "encryption": "none"
                  },
                  "streamSettings": {
                    "network": "tcp",
                    "security": "reality",
                    "realitySettings": {
                      "serverName": "cdn.example.com",
                      "fingerprint": "chrome",
                      "publicKey": "pubKey123",
                      "shortId": "abcd"
                    }
                  }
                }
              ]
            }
            """;

        var flatUri = V2FluxShareHelper.TryBuildShareUriFromJson(flatJson, "NL Flat");
        await Assert.That(flatUri).IsNotNull();
        await Assert.That(flatUri!).StartsWith("vless://11111111-2222-3333-4444-555555555555@nl.example.com:443?");
        await Assert.That(flatUri).Contains("security=reality");
        await Assert.That(flatUri).Contains("pbk=pubKey123");
        await Assert.That(flatUri).Contains("flow=xtls-rprx-vision");
        await Assert.That(flatUri).Contains("#NL%20Flat");

        const string legacyJson = """
            {
              "outbounds": [
                {
                  "tag": "proxy",
                  "protocol": "vless",
                  "settings": {
                    "vnext": [
                      {
                        "address": "de.example.com",
                        "port": 8443,
                        "users": [{ "id": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "encryption": "none" }]
                      }
                    ]
                  },
                  "streamSettings": {
                    "network": "ws",
                    "security": "tls",
                    "tlsSettings": { "serverName": "ws.example.com" },
                    "wsSettings": { "path": "/v2", "host": "ws.example.com" }
                  }
                }
              ]
            }
            """;

        var legacyUri = V2FluxShareHelper.TryBuildShareUriFromJson(legacyJson, "DE Legacy");
        await Assert.That(legacyUri).IsNotNull();
        await Assert.That(legacyUri!).StartsWith("vless://aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee@de.example.com:8443?");
        await Assert.That(legacyUri).Contains("type=ws");
        await Assert.That(legacyUri).Contains("security=tls");
        await Assert.That(legacyUri).Contains("path=%2Fv2");
    }

    [Test]
    public async Task TrafficSamplerParsesAndFormatsSpeeds()
    {
        var ok = V2FluxTrafficSampler.TryParseTrafficLine("""{"up":1536,"down":2621440}""", out var down, out var up);
        await Assert.That(ok).IsTrue();
        await Assert.That(down).IsEqualTo(2_621_440L);
        await Assert.That(up).IsEqualTo(1_536L);

        await Assert.That(V2FluxTrafficSampler.TryParseTrafficLine("not-json", out _, out _)).IsFalse();
        await Assert.That(V2FluxTrafficSampler.FormatSpeed(0)).IsEqualTo("0 Б/с");
        await Assert.That(V2FluxTrafficSampler.FormatSpeed(512)).IsEqualTo("512 Б/с");
        await Assert.That(V2FluxTrafficSampler.FormatSpeed(1536)).IsEqualTo("1.5 КБ/с");
        await Assert.That(V2FluxTrafficSampler.FormatSpeed(2_621_440)).IsEqualTo("2.5 МБ/с");
    }

    [Test]
    public async Task ProcessKillerProtectsSystemAndSelfProcesses()
    {
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("v2Flux.exe")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("xray.exe")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("mihomo")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("sing-box")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("System")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("")).IsTrue();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName(@"C:\Windows\System32\svchost.exe")).IsTrue();

        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("qbittorrent.exe")).IsFalse();
        await Assert.That(V2FluxProcessKiller.IsProtectedProcessName("chrome")).IsFalse();
        await Assert.That(V2FluxProcessKiller.NormalizeProcessName(@"C:\Program Files\App\browser.exe")).IsEqualTo("browser");
    }

    [Test]
    public async Task ObservableEntitiesRaisePropertyChangedWithoutExtraPublicProperties()
    {
        var baseProps = typeof(ObservableEntityBase).GetProperties(
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        await Assert.That(baseProps).IsEmpty();

        var events = new List<string?>();

        var profile = new ServiceLib.Models.Entities.ProfileItem();
        profile.PropertyChanged += (_, e) => events.Add(e.PropertyName);
        profile.Remarks = "NL-01";
        profile.Remarks = "NL-01"; // duplicate must not fire

        var sub = new ServiceLib.Models.Entities.SubItem();
        sub.PropertyChanged += (_, e) => events.Add(e.PropertyName);
        sub.Url = "https://example.com/sub";
        sub.Url = "https://example.com/sub";

        var routing = new ServiceLib.Models.Entities.RoutingItem();
        routing.PropertyChanged += (_, e) => events.Add(e.PropertyName);
        routing.Remarks = "Custom";
        routing.Remarks = "Custom";

        var webdav = new WebDavItem();
        webdav.PropertyChanged += (_, e) => events.Add(e.PropertyName);
        webdav.Url = "https://dav.example.com";
        webdav.Url = "https://dav.example.com";

        await Assert.That(events.SequenceEqual([
            nameof(ServiceLib.Models.Entities.ProfileItem.Remarks),
            nameof(ServiceLib.Models.Entities.SubItem.Url),
            nameof(ServiceLib.Models.Entities.RoutingItem.Remarks),
            nameof(WebDavItem.Url)
        ])).IsTrue();
    }
}
