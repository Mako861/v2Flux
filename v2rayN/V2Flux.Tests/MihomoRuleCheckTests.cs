using System.Text.Json;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class MihomoRuleCheckTests
{
    private static BridgePlan TestPlan(string? directInterface = "eth0")
        => new(
            BridgePort: 10880,
            BridgeUser: "u",
            BridgePass: "p",
            ProtectPort: 10881,
            ProtectKeyBase64: Convert.ToBase64String(new byte[16]),
            MainTag: "proxy",
            MainProtocol: "vless",
            SourceHash: "hash1234",
            DirectInterface: directInterface);

    private static MihomoGenerationInput RuleModeInput(
        ConvertedRules? converted = null,
        IReadOnlyList<UserRule>? userRules = null,
        string? directInterface = "eth0")
        => new(
            TestPlan(directInterface),
            converted ?? new(["DOMAIN,sub.example,→ Xray", "IP-CIDR,192.0.2.0/24,DIRECT,no-resolve"], new ConversionReport()),
            userRules ?? [new("DOMAIN", "top.example", "DIRECT", Placement: UserRulePlacement.Top)],
            MihomoMode.Rule,
            ControllerPort: 19090);

    private static MihomoGenerationInput GlobalModeInput(
        ConvertedRules? converted = null,
        IReadOnlyList<UserRule>? globalRules = null,
        bool includeReject = true,
        string? directInterface = "eth0")
        => new(
            TestPlan(directInterface),
            converted ?? new(["DOMAIN,ad.example,REJECT", "DOMAIN,local.example,DIRECT", "DOMAIN,proxy.example,→ Xray"], new ConversionReport()),
            [],
            MihomoMode.Global,
            ControllerPort: 19090,
            GlobalUserRules: globalRules ?? [],
            IncludeSubscriptionRejectInGlobal: includeReject);

    [Test]
    public async Task RuleModeMatchesIndependentReferenceTable()
    {
        var input = RuleModeInput(
            converted: new(
            [
                "DOMAIN,sub.example,→ Xray",
                "IP-CIDR,192.0.2.0/24,DIRECT,no-resolve",
                "IP-CIDR6,2001:0db8:0000:0000::1/64,DIRECT,no-resolve",
                "DST-PORT,443-443,REJECT"
            ], new ConversionReport()),
            userRules:
            [
                new("DOMAIN", "top.example", "DIRECT", Placement: UserRulePlacement.Top),
                new("DOMAIN-SUFFIX", "bottom.example", "PROXY", Placement: UserRulePlacement.Bottom)
            ]);

        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);

        using var doc = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"TOP.EXAMPLE","proxy":"DIRECT"},
          {"type":"Domain","payload":"sub.example","proxy":"→ Xray"},
          {"type":"IPCIDR","payload":"192.0.2.99/24","proxy":"DIRECT"},
          {"type":"IPCIDR","payload":"2001:db8::/64","proxy":"DIRECT"},
          {"type":"DstPort","payload":"443","proxy":"REJECT"},
          {"type":"DomainSuffix","payload":"bottom.example","proxy":"→ Xray"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """);

        await Assert.That(check.Matches(doc.RootElement)).IsTrue();
    }

    [Test]
    public async Task RejectsSwappedSubnetSwappedMatchAndEmptyObjects()
    {
        var input = RuleModeInput();
        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);

        const string validJson = """
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"top.example","proxy":"DIRECT"},
          {"type":"Domain","payload":"sub.example","proxy":"→ Xray"},
          {"type":"IPCIDR","payload":"192.0.2.0/24","proxy":"DIRECT"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """;

        using (var valid = JsonDocument.Parse(validJson))
        {
            await Assert.That(check.Matches(valid.RootElement)).IsTrue();
        }

        // B1.2: swapped IP-CIDR subnet with identical DIRECT policy and identical table length.
        using (var swappedSubnet = JsonDocument.Parse(validJson.Replace("192.0.2.0/24", "198.51.100.0/24")))
        {
            await Assert.That(check.Matches(swappedSubnet.RootElement)).IsFalse();
        }

        // B1.2: swapped final MATCH policy to DIRECT.
        using (var swappedMatch = JsonDocument.Parse(validJson.Replace("""{"type":"Match","payload":"","proxy":"→ Xray"}""", """{"type":"Match","payload":"","proxy":"DIRECT"}""")))
        {
            await Assert.That(check.Matches(swappedMatch.RootElement)).IsFalse();
        }

        // B1.2: swapped rule type at same length (Domain -> DomainSuffix).
        using (var swappedType = JsonDocument.Parse(validJson.Replace("""{"type":"Domain","payload":"top.example" """, """{"type":"DomainSuffix","payload":"top.example" """).Replace("""{"type":"Domain","payload":"top.example",""", """{"type":"DomainSuffix","payload":"top.example",""")))
        {
            await Assert.That(check.Matches(swappedType.RootElement)).IsFalse();
        }

        // Policy changed DIRECT -> REJECT.
        using (var swappedPolicy = JsonDocument.Parse(validJson.Replace("""192.0.2.0/24","proxy":"DIRECT""", """192.0.2.0/24","proxy":"REJECT""")))
        {
            await Assert.That(check.Matches(swappedPolicy.RootElement)).IsFalse();
        }

        // Disabled rule must be rejected.
        using (var disabled = JsonDocument.Parse(validJson.Replace("""{"type":"Domain","payload":"top.example","proxy":"DIRECT"}""", """{"type":"Domain","payload":"top.example","proxy":"DIRECT","extra":{"disabled":true}}""")))
        {
            await Assert.That(check.Matches(disabled.RootElement)).IsFalse();
        }
    }

    [Test]
    public async Task RulePolicyAliasesAreComparedByCanonicalMeaning()
    {
        var input = RuleModeInput();
        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);
        using var valid = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"top.example","proxy":"DIRECT"},
          {"type":"Domain","payload":"sub.example","proxy":"→ Xray"},
          {"type":"IPCIDR","payload":"192.0.2.0/24","proxy":"DIRECT"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """);
        await Assert.That(check.Matches(valid.RootElement)).IsTrue();
    }

    [Test]
    public async Task GlobalModeWithZeroUserRulesRejectsEmptyObjectsAndChecksSubscriptionRules()
    {
        var input = GlobalModeInput(includeReject: true);
        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);

        await Assert.That(check.Count).IsEqualTo(5);

        using (var emptyObjects = JsonDocument.Parse("[{},{},{},{},{}]"))
        {
            await Assert.That(check.Matches(emptyObjects.RootElement)).IsFalse();
        }

        using (var valid = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"ad.example","proxy":"REJECT"},
          {"type":"Domain","payload":"local.example","proxy":"DIRECT"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """))
        {
            await Assert.That(check.Matches(valid.RootElement)).IsTrue();
        }
    }

    [Test]
    public async Task GlobalModeRespectsExcludeRejectSetting()
    {
        var input = GlobalModeInput(includeReject: false);
        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);

        using var valid = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"local.example","proxy":"DIRECT"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """);

        await Assert.That(check.Matches(valid.RootElement)).IsTrue();
    }

    [Test]
    public async Task RejectsWrongFinalRuleTypeAndPrefixLength()
    {
        var input = RuleModeInput();
        MihomoConfigGenerator.Generate(input, out _, out var expected);
        var check = MihomoRuleCheck.Create(input, expected);

        using (var wrongFinalType = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"top.example","proxy":"DIRECT"},
          {"type":"Domain","payload":"sub.example","proxy":"→ Xray"},
          {"type":"IPCIDR","payload":"192.0.2.0/24","proxy":"DIRECT"},
          {"type":"Domain","payload":"","proxy":"→ Xray"}
        ]
        """))
        {
            await Assert.That(check.Matches(wrongFinalType.RootElement)).IsFalse();
        }

        using (var wrongPrefix = JsonDocument.Parse("""
        [
          {"type":"GeoSite","payload":"private","proxy":"DIRECT"},
          {"type":"GeoIP","payload":"private","proxy":"DIRECT"},
          {"type":"Domain","payload":"top.example","proxy":"DIRECT"},
          {"type":"Domain","payload":"sub.example","proxy":"→ Xray"},
          {"type":"IPCIDR","payload":"192.0.2.0/25","proxy":"DIRECT"},
          {"type":"Match","payload":"","proxy":"→ Xray"}
        ]
        """))
        {
            await Assert.That(check.Matches(wrongPrefix.RootElement)).IsFalse();
        }
    }
}
