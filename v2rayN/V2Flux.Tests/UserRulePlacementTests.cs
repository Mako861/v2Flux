using System.Text.Json;
using System.Text.Json.Nodes;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class UserRulePlacementTests
{
    private static BridgePlan DummyPlan() => new(
        BridgePort: 2080,
        BridgeUser: "u",
        BridgePass: "p",
        ProtectPort: 2081,
        ProtectKeyBase64: Convert.ToBase64String(new byte[16]),
        MainTag: "proxy",
        MainProtocol: "vless",
        SourceHash: "hash");

    private static List<string> ExtractRules(string yaml)
    {
        var rules = new List<string>();
        var inRules = false;
        foreach (var raw in yaml.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = raw.Trim();
            if (trimmed == "rules:")
            {
                inRules = true;
                continue;
            }
            if (!inRules)
            {
                continue;
            }
            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                var value = trimmed[2..].Trim().Trim('\'');
                rules.Add(value);
            }
        }
        return rules;
    }

    [Test]
    public async Task DocumentAndRuntimeParserRoundTripSplitSections()
    {
        const string text = """
            DOMAIN,up-one.test,DIRECT
            # USER_DOWN_RULES
            DOMAIN,down-one.test,REJECT
            # off: DOMAIN,down-off.test,DIRECT
            # USER_UP_RULES
            DOMAIN,up-two.test,PROXY
            """;

        var entries = UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName);
        var rules = entries.Where(e => e.Rule is not null).ToList();
        await Assert.That(rules.Count).IsEqualTo(4);
        await Assert.That(rules[0].Rule!.Placement).IsEqualTo(UserRulePlacement.Top);
        await Assert.That(rules[1].Rule!.Placement).IsEqualTo(UserRulePlacement.Bottom);
        await Assert.That(rules[2].Rule!.Placement).IsEqualTo(UserRulePlacement.Bottom);
        await Assert.That(rules[3].Rule!.Placement).IsEqualTo(UserRulePlacement.Top);

        var serialized = UserRulesDocument.Serialize(entries);
        await Assert.That(serialized).Contains(UserRulesDocument.DownSectionMarker);
        await Assert.That(serialized).Contains(UserRulesDocument.UpSectionMarker);

        var reparsed = UserRuleTextParser.Parse(serialized, MihomoConfigGenerator.ProxyName);
        await Assert.That(reparsed.Count).IsEqualTo(3);
        await Assert.That(reparsed[0].Placement).IsEqualTo(UserRulePlacement.Top);
        await Assert.That(reparsed[1].Placement).IsEqualTo(UserRulePlacement.Bottom);
        await Assert.That(reparsed[2].Placement).IsEqualTo(UserRulePlacement.Top);
    }

    [Test]
    public async Task GeneratorUsesExactFallbackPositionsWhenMarkersAreAbsent()
    {
        var routing = new JsonArray
        {
            new JsonObject { ["domain"] = new JsonArray("full:sub-one.test"), ["outboundTag"] = "proxy" },
            new JsonObject { ["domain"] = new JsonArray("full:sub-two.test"), ["outboundTag"] = "direct" }
        };
        var converted = XrayRuleConverter.Convert(routing, "proxy", MihomoConfigGenerator.ProxyName);
        var userRules = new[]
        {
            new UserRule("DOMAIN", "up.test", "DIRECT", Placement: UserRulePlacement.Top),
            new UserRule("DOMAIN", "down.test", "REJECT", Placement: UserRulePlacement.Bottom)
        };

        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            DummyPlan(), converted, userRules, MihomoMode.Rule), out var count);
        var rules = ExtractRules(yaml);

        var sysIdx = rules.FindIndex(r => r == "GEOIP,private,DIRECT,no-resolve");
        var upIdx = rules.FindIndex(r => r == "DOMAIN,up.test,DIRECT");
        var subOneIdx = rules.FindIndex(r => r == $"DOMAIN,sub-one.test,{MihomoConfigGenerator.ProxyName}");
        var subTwoIdx = rules.FindIndex(r => r == "DOMAIN,sub-two.test,DIRECT");
        var downIdx = rules.FindIndex(r => r == "DOMAIN,down.test,REJECT");
        var matchIdx = rules.FindIndex(r => r.StartsWith("MATCH,", StringComparison.Ordinal));

        await Assert.That(upIdx).IsGreaterThan(sysIdx);
        await Assert.That(upIdx).IsLessThan(subOneIdx);
        await Assert.That(subTwoIdx).IsLessThan(downIdx);
        await Assert.That(downIdx).IsEqualTo(matchIdx - 1);

        var check = MihomoRuleCheck.Create(new MihomoGenerationInput(
            DummyPlan(), converted, userRules, MihomoMode.Rule), count);
        var liveTable = JsonSerializer.SerializeToElement(rules.Select(line =>
        {
            var noResolve = line.EndsWith(",no-resolve", StringComparison.Ordinal);
            var clean = noResolve ? line[..^11] : line;
            var first = clean.IndexOf(',');
            var last = clean.LastIndexOf(',');
            var type = first > 0 ? clean[..first].Replace("-", "") : "Match";
            var payload = first > 0 && last > first ? clean[(first + 1)..last] : "";
            var proxy = last >= 0 ? clean[(last + 1)..] : clean;
            return new { type, payload, proxy };
        }));
        await Assert.That(check.Matches(liveTable)).IsTrue();
    }

    [Test]
    public async Task GeneratorRespectsBothSplitMarkers()
    {
        var routing = new JsonArray
        {
            new JsonObject { ["domain"] = new JsonArray("full:before-up.test"), ["outboundTag"] = "direct" },
            new JsonObject { ["ruleTag"] = "USER_UP_RULES" },
            new JsonObject { ["domain"] = new JsonArray("full:middle.test"), ["outboundTag"] = "proxy" },
            new JsonObject { ["ruleTag"] = "USER_DOWN_RULES" },
            new JsonObject { ["domain"] = new JsonArray("full:after-down.test"), ["outboundTag"] = "direct" }
        };
        var converted = XrayRuleConverter.Convert(routing, "proxy", MihomoConfigGenerator.ProxyName);
        var userRules = new[]
        {
            new UserRule("DOMAIN", "up.test", "REJECT", Placement: UserRulePlacement.Top),
            new UserRule("DOMAIN", "down.test", "DIRECT", Placement: UserRulePlacement.Bottom)
        };

        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            DummyPlan(), converted, userRules, MihomoMode.Rule), out _);
        var rules = ExtractRules(yaml);

        var beforeUp = rules.FindIndex(r => r == "DOMAIN,before-up.test,DIRECT");
        var upIdx = rules.FindIndex(r => r == "DOMAIN,up.test,REJECT");
        var middle = rules.FindIndex(r => r == $"DOMAIN,middle.test,{MihomoConfigGenerator.ProxyName}");
        var downIdx = rules.FindIndex(r => r == "DOMAIN,down.test,DIRECT");
        var afterDown = rules.FindIndex(r => r == "DOMAIN,after-down.test,DIRECT");

        await Assert.That(beforeUp).IsLessThan(upIdx);
        await Assert.That(upIdx).IsLessThan(middle);
        await Assert.That(middle).IsLessThan(downIdx);
        await Assert.That(downIdx).IsLessThan(afterDown);
    }

    [Test]
    public async Task GeneratorRespectsSingleUpOrSingleDownMarker()
    {
        var onlyUp = new JsonArray
        {
            new JsonObject { ["domain"] = new JsonArray("full:pre.test"), ["outboundTag"] = "direct" },
            new JsonObject { ["ruleTag"] = "USER_UP_RULES" },
            new JsonObject { ["domain"] = new JsonArray("full:sub.test"), ["outboundTag"] = "proxy" }
        };
        var rules = new[]
        {
            new UserRule("DOMAIN", "up.test", "DIRECT", Placement: UserRulePlacement.Top),
            new UserRule("DOMAIN", "down.test", "REJECT", Placement: UserRulePlacement.Bottom)
        };

        var upYaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            DummyPlan(), XrayRuleConverter.Convert(onlyUp, "proxy", MihomoConfigGenerator.ProxyName), rules, MihomoMode.Rule), out _);
        var upList = ExtractRules(upYaml);
        await Assert.That(upList.FindIndex(r => r == "DOMAIN,pre.test,DIRECT")).IsLessThan(upList.FindIndex(r => r == "DOMAIN,up.test,DIRECT"));
        await Assert.That(upList.FindIndex(r => r == "DOMAIN,up.test,DIRECT")).IsLessThan(upList.FindIndex(r => r == $"DOMAIN,sub.test,{MihomoConfigGenerator.ProxyName}"));
        await Assert.That(upList.FindIndex(r => r == "DOMAIN,down.test,REJECT")).IsEqualTo(upList.Count - 2);

        var onlyDown = new JsonArray
        {
            new JsonObject { ["domain"] = new JsonArray("full:sub.test"), ["outboundTag"] = "proxy" },
            new JsonObject { ["ruleTag"] = "USER_DOWN_RULES" },
            new JsonObject { ["domain"] = new JsonArray("full:tail.test"), ["outboundTag"] = "direct" }
        };
        var downYaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            DummyPlan(), XrayRuleConverter.Convert(onlyDown, "proxy", MihomoConfigGenerator.ProxyName), rules, MihomoMode.Rule), out _);
        var downList = ExtractRules(downYaml);
        await Assert.That(downList.FindIndex(r => r == "DOMAIN,up.test,DIRECT")).IsLessThan(downList.FindIndex(r => r == $"DOMAIN,sub.test,{MihomoConfigGenerator.ProxyName}"));
        await Assert.That(downList.FindIndex(r => r == $"DOMAIN,sub.test,{MihomoConfigGenerator.ProxyName}")).IsLessThan(downList.FindIndex(r => r == "DOMAIN,down.test,REJECT"));
        await Assert.That(downList.FindIndex(r => r == "DOMAIN,down.test,REJECT")).IsLessThan(downList.FindIndex(r => r == "DOMAIN,tail.test,DIRECT"));
    }

    [Test]
    public async Task TrailingUserDownRulesStaysAfterIpIfNonMatchPass2BeforeMatch()
    {
        var routing = new JsonArray
        {
            new JsonObject { ["ip"] = new JsonArray("8.8.8.8/32"), ["outboundTag"] = "proxy" },
            new JsonObject { ["ruleTag"] = "USER_UP_RULES" },
            new JsonObject { ["domain"] = new JsonArray("full:mid.test"), ["outboundTag"] = "proxy" },
            new JsonObject { ["ip"] = new JsonArray("geoip:ru"), ["outboundTag"] = "direct" },
            new JsonObject { ["ruleTag"] = "USER_DOWN_RULES" }
        };
        var converted = XrayRuleConverter.Convert(routing, "proxy", MihomoConfigGenerator.ProxyName,
            domainStrategy: "IPIfNonMatch");
        var userRules = new[]
        {
            new UserRule("DOMAIN", "up.test", MihomoConfigGenerator.ProxyName, Placement: UserRulePlacement.Top),
            new UserRule("DOMAIN", "down.test", "REJECT", Placement: UserRulePlacement.Bottom)
        };

        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            DummyPlan(), converted, userRules, MihomoMode.Rule), out var count);
        var rules = ExtractRules(yaml);

        var pass1Dns = rules.FindIndex(r => r == $"IP-CIDR,8.8.8.8/32,{MihomoConfigGenerator.ProxyName},no-resolve");
        var upIdx = rules.FindIndex(r => r == $"DOMAIN,up.test,{MihomoConfigGenerator.ProxyName}");
        var midIdx = rules.FindIndex(r => r == $"DOMAIN,mid.test,{MihomoConfigGenerator.ProxyName}");
        var pass2Dns = rules.FindIndex(r => r == $"IP-CIDR,8.8.8.8/32,{MihomoConfigGenerator.ProxyName}");
        var pass2Ru = rules.FindIndex(r => r == "GEOIP,ru,DIRECT");
        var downIdx = rules.FindIndex(r => r == "DOMAIN,down.test,REJECT");
        var matchIdx = rules.FindIndex(r => r.StartsWith("MATCH,", StringComparison.Ordinal));

        await Assert.That(pass1Dns).IsLessThan(upIdx);
        await Assert.That(upIdx).IsLessThan(midIdx);
        await Assert.That(midIdx).IsLessThan(pass2Dns);
        await Assert.That(pass2Dns).IsLessThan(downIdx);
        await Assert.That(pass2Ru).IsLessThan(downIdx);
        await Assert.That(downIdx).IsEqualTo(matchIdx - 1);

        var check = MihomoRuleCheck.Create(new MihomoGenerationInput(
            DummyPlan(), converted, userRules, MihomoMode.Rule), count);
        var liveTable = JsonSerializer.SerializeToElement(rules.Select(line =>
        {
            var noResolve = line.EndsWith(",no-resolve", StringComparison.Ordinal);
            var clean = noResolve ? line[..^11] : line;
            var first = clean.IndexOf(',');
            var last = clean.LastIndexOf(',');
            var type = first > 0 ? clean[..first].Replace("-", "") : "Match";
            var payload = first > 0 && last > first ? clean[(first + 1)..last] : "";
            var proxy = last >= 0 ? clean[(last + 1)..] : clean;
            return new { type, payload, proxy };
        }));
        await Assert.That(check.Matches(liveTable)).IsTrue();
    }
}
