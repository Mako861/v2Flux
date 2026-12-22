using System.Text.Json.Nodes;
using V2Flux.Core;

namespace V2Flux.Tests;

public class RoutingEdgeCasesTests
{
    [Test]
    [Arguments("null")]
    [Arguments("false")]
    public async Task MalformedRuleStopsLaterDirectRulesAndCatchAll(string malformed)
    {
        var converted = Convert($$"""[{"domain":["full:first.test"],"outboundTag":"proxy"},{{malformed}},{"domain":["full:later.test"],"outboundTag":"direct"},{"network":"tcp,udp","outboundTag":"direct"}]""");
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Lines).Contains("DOMAIN,first.test,→ Xray");
        await Assert.That(converted.Lines).DoesNotContain("DOMAIN,later.test,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsNull();
        await Assert.That(converted.Report.Skipped[0]).Contains("not an object");
    }

    [Test]
    public async Task UnsupportedFinalRuleIsReportedAsIncomplete()
    {
        var converted = Convert("""[{"outboundTag":"other"}]""");
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.CatchAllPolicy).IsNull();
    }

    [Test]
    public async Task CaseInsensitiveFieldsPreserveCompoundRulesAndUserMarker()
    {
        var converted = Convert("""
        [{"Type":"field","Domain":["full:a.test","full:b.test"],"Port":"443","OutboundTag":"direct"},
         {"RuleTag":"USER_CUSTOM_RULES"}, {"Network":"tcp,udp","OutboundTag":"proxy"}]
        """);
        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Lines).Contains("AND,((OR,((DOMAIN,a.test),(DOMAIN,b.test))),(DST-PORT,443)),DIRECT");
        await Assert.That(converted.Lines).Contains(XrayRuleConverter.UserRulesInsertion);
        await Assert.That(converted.CatchAllPolicy).IsEqualTo(MihomoConfigGenerator.ProxyName);
    }

    [Test]
    public async Task ConflictingCaseAliasesFailSafeBeforeDirectRules()
    {
        var converted = Convert("""[{"domain":["full:a.test"],"Domain":["full:b.test"],"outboundTag":"proxy"},{"domain":["full:later.test"],"outboundTag":"direct"}]""");
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped[0]).Contains("duplicate case-insensitive");
        await Assert.That(converted.Lines).DoesNotContain("DOMAIN,later.test,DIRECT");
    }

    [Test]
    [Arguments("""{"routing":{"rules":{}}}""")]
    [Arguments("""{"routing":{"domainStrategy":17}}""")]
    [Arguments("""{"routing":{"rules":[],"Rules":[]}}""")]
    [Arguments("""{"routing":{},"Routing":{}}""")]
    [Arguments("""{"routing":{"balancers":{}}}""")]
    public async Task MalformedRoutingStructureProducesExplicitIncompleteReport(string source)
    {
        var routing = RoutingInput.Read(JsonNode.Parse(source)!.AsObject());
        await Assert.That(routing.ShapeError).IsNotNull();
        var converted = XrayRuleConverter.Convert(routing.Rules, "proxy", MihomoConfigGenerator.ProxyName,
            routingShapeError: routing.ShapeError);
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped).Count().IsEqualTo(1);
    }

    [Test]
    public async Task UnknownDomainStrategyAndBalancerReferenceAreConservative()
    {
        var unknown = XrayRuleConverter.Convert(JsonNode.Parse("""[{"network":"tcp,udp","outboundTag":"direct"}]""")!.AsArray(),
            "proxy", MihomoConfigGenerator.ProxyName, domainStrategy: "Unrecognized");
        await Assert.That(unknown.Report.Incomplete).IsTrue();
        await Assert.That(unknown.CatchAllPolicy).IsNull();
        var balanced = XrayRuleConverter.Convert(JsonNode.Parse("""[{"domain":["full:a.test"],"balancerTag":"remote"},{"network":"tcp,udp","outboundTag":"direct"}]""")!.AsArray(),
            "proxy", MihomoConfigGenerator.ProxyName, routingBalancersPresent: true);
        await Assert.That(balanced.Report.Incomplete).IsTrue();
        await Assert.That(balanced.Report.Warnings.Single()).Contains("routing.balancers");
        await Assert.That(balanced.CatchAllPolicy).IsNull();
    }

    [Test]
    public async Task AmbiguousInboundTopologyCannotMakeRuleProvablyDead()
    {
        var source = JsonNode.Parse("""{"inbounds":[{"tag":"dnsapp"}],"Inbounds":[]}""")!.AsObject();
        var tags = RoutingInput.ReadSourceInboundTags(source);
        await Assert.That(tags).IsNull();
        var converted = XrayRuleConverter.Convert(JsonNode.Parse("""[{"inboundTag":["dnsapp"],"outboundTag":"proxy"},{"network":"tcp,udp","outboundTag":"direct"}]""")!.AsArray(),
            "proxy", MihomoConfigGenerator.ProxyName, sourceInboundTags: tags);
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.CatchAllPolicy).IsNull();
    }

    [Test]
    public async Task SecondPassRetainsUserRuleAtMarkerWithoutDuplicatingItsPolicy()
    {
        var rules = JsonNode.Parse("""[{"ip":["203.0.113.1"],"outboundTag":"proxy"},{"ruleTag":"USER_CUSTOM_RULES"},{"domain":["full:after.test"],"outboundTag":"direct"}]""")!.AsArray();
        var converted = XrayRuleConverter.Convert(rules, "proxy", MihomoConfigGenerator.ProxyName, domainStrategy: "IPIfNonMatch");
        var plan = new BridgePlan(2080, "test-user", "test-password", 2081, System.Convert.ToBase64String(new byte[16]), "proxy", "vless", "hash");
        var yaml = MihomoConfigGenerator.Generate(new(plan, converted, [new("IP-CIDR", "192.0.2.0/24", "DIRECT", ["no-resolve"])]));
        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(yaml.Split("IP-CIDR,192.0.2.0/24,DIRECT,no-resolve").Length).IsEqualTo(2);
        await Assert.That(yaml.IndexOf("IP-CIDR,192.0.2.0/24", StringComparison.Ordinal))
            .IsLessThan(yaml.IndexOf("DOMAIN,after.test,DIRECT", StringComparison.Ordinal));
        await Assert.That(yaml.Contains("IP-CIDR,203.0.113.1/32,→ Xray'", StringComparison.Ordinal)).IsTrue();
    }

    private static ConvertedRules Convert(string rules) => XrayRuleConverter.Convert(JsonNode.Parse(rules)!.AsArray(), "proxy", MihomoConfigGenerator.ProxyName);
}
