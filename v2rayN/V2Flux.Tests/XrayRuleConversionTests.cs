using System.Diagnostics;
using System.Text.Json.Nodes;
using V2Flux.Core;

namespace V2Flux.Tests;

/// <summary>
/// Regression coverage for routing conversion into Mihomo. In particular,
/// subscription configs commonly start with an inbound-specific DNS rule
/// (inboundTag = dnsapp); migration to the single v2fl-bridge inbound must not
/// drop every later rule such as torrent DIRECT rules.
/// </summary>
public class XrayRuleConversionTests
{
    private const string Remote = "proxy";
    private const string Bridge = "v2fl-bridge";

    [Test]
    public async Task RemovedInboundRuleIsInformationalAndTorrentDirectRulesSurvive()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","ruleTag":"DNS-DOH","inboundTag":["dnsapp"],"outboundTag":"proxy"},
          {"type":"field","ruleTag":"local","ip":["geoip:private"],"outboundTag":"direct"},
          {"type":"field","ruleTag":"torrent-port","port":"6881-6999","outboundTag":"direct"},
          {"type":"field","ruleTag":"torrent-process","process":["regexp:(?i)^qbittorrent(?:\\.exe)?$","regexp:(?i)^transmission(?:-qt)?(?:\\.exe)?$"],"outboundTag":"direct"},
          {"type":"field","ruleTag":"final","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            new Dictionary<string, string> { [Remote] = "vless", ["direct"] = "freedom" },
            sourceInboundTags: ["tun", "socks", "http"]);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).Count().IsEqualTo(1);
        await Assert.That(converted.Report.Skipped[0]).Contains("inboundTag [dnsapp]");
        await Assert.That(converted.Report.Skipped[0]).Contains("informational skip only");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
        await Assert.That(converted.Lines).Contains("GEOIP,private,DIRECT,no-resolve");
        await Assert.That(converted.Lines).Contains("DST-PORT,6881-6999,DIRECT");
        await Assert.That(converted.Lines.Any(line => line.StartsWith("PROCESS-NAME-REGEX,(?i)^qbittorrent", StringComparison.Ordinal) && line.EndsWith(",DIRECT", StringComparison.Ordinal))).IsTrue();

        var yaml = MihomoConfigGenerator.Generate(new(Plan(), converted));
        await Assert.That(yaml).Contains("geodata-loader: memconservative");
        await Assert.That(yaml).Contains("DST-PORT,6881-6999,DIRECT");
        await Assert.That(yaml).Contains("torrent-process");
        await Assert.That(yaml).Contains("incomplete=false");
        await Assert.That(yaml).DoesNotContain("fail-safe fallback");
        await Assert.That(yaml.TrimEnd().EndsWith("'MATCH,DIRECT'")).IsTrue();
        await Assert.That(yaml).DoesNotContain($"'MATCH,{MihomoConfigGenerator.ProxyName}'");
    }

    [Test]
    public async Task BridgeInboundTagRuleKeepsOtherMatchersAndCanBeCatchAll()
    {
        var rules = JsonNode.Parse($$"""
        [
          {"type":"field","ruleTag":"bridge-domain","inboundTag":["{{Bridge}}"],"domain":["full:bridge.test"],"outboundTag":"direct"},
          {"type":"field","ruleTag":"bridge-final","inboundTag":"{{Bridge}}","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).IsEmpty();
        await Assert.That(converted.Lines).Contains("DOMAIN,bridge.test,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");

        var nonFinal = XrayRuleConverter.Convert(JsonNode.Parse($$"""
        [
          {"type":"field","inboundTag":["{{Bridge}}"],"outboundTag":"direct"},
          {"type":"field","domain":["full:later.test"],"outboundTag":"proxy"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray(), Remote, MihomoConfigGenerator.ProxyName);
        await Assert.That(nonFinal.Report.Incomplete).IsTrue();
        await Assert.That(nonFinal.CatchAllPolicy).IsNull();
        await Assert.That(nonFinal.Lines).DoesNotContain("DOMAIN,later.test,→ Xray");
    }

    [Test]
    public async Task ExtendedInboundDeadRuleDoesNotHideUnsupportedOtherMatchers()
    {
        // inboundTag is ANDed with every other condition. When the inbound tag
        // itself refers to a removed inbound, the whole rule is dead even if it
        // also carries a matcher we cannot translate (e.g. protocol).
        var rules = JsonNode.Parse("""
        [
          {"type":"field","inboundTag":["dnsapp"],"protocol":"bittorrent","outboundTag":"direct"},
          {"type":"field","domain":["full:after.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            sourceInboundTags: ["tun", "socks", "http"]);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).Count().IsEqualTo(1);
        await Assert.That(converted.Lines).Contains("DOMAIN,after.test,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
    }

    [Test]
    [Arguments("""[]""")]
    [Arguments("""42""")]
    [Arguments("""[""]""")]
    [Arguments("""["dnsapp",""]""")]
    [Arguments("""["bad\ntag"]""")]
    public async Task InvalidInboundTagStillFailsClosed(string inboundTag)
    {
        var rules = JsonNode.Parse($$"""
        [
          {"type":"field","inboundTag":{{inboundTag}},"outboundTag":"proxy"},
          {"type":"field","domain":["full:later.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped.Single()).Contains("invalid or empty inboundTag");
        await Assert.That(converted.CatchAllPolicy).IsNull();
        await Assert.That(converted.Lines).IsEmpty();
    }

    [Test]
    public async Task DeadInboundAndBridgeInboundAreCommutativeWithOtherUnsupportedFields()
    {
        var rules = JsonNode.Parse($$"""
        [
          {"type":"field","inboundTag":["{{Bridge}}"],"protocol":"bittorrent","outboundTag":"direct"},
          {"type":"field","domain":["full:later.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        // The bridge tag matches adapted traffic, so the untranslatable protocol
        // matcher remains decision-affecting and later DIRECT rules are dropped.
        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped.Single()).Contains("unsupported rule field");
        await Assert.That(converted.CatchAllPolicy).IsNull();
        await Assert.That(converted.Lines).IsEmpty();
    }

    [Test]
    public async Task OriginalInboundRuleStaysFailSafeWhenItsTrafficMayEnterTheBridge()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","inboundTag":["tun"],"outboundTag":"block"},
          {"type":"field","domain":["full:after.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            sourceInboundTags: ["tun", "socks", "http"]);

        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped.Single()).Contains("original inbound");
        await Assert.That(converted.Lines).IsEmpty();
        await Assert.That(converted.CatchAllPolicy).IsNull();
        await Assert.That(MihomoConfigGenerator.Generate(new(Plan(), converted)).TrimEnd().EndsWith("'MATCH,→ Xray'")).IsTrue();

        // Without source-inbound knowledge the safe default is fail-safe as well.
        var unknownSource = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);
        await Assert.That(unknownSource.Report.Incomplete).IsTrue();

        // A tag that exists in neither the source inbounds nor the bridge is dead
        // and must not block later rules.
        var dead = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            sourceInboundTags: ["socks", "http"]);
        await Assert.That(dead.Report.Incomplete).IsFalse();
        await Assert.That(dead.Lines).Contains("DOMAIN,after.test,DIRECT");
        await Assert.That(dead.CatchAllPolicy).IsEqualTo("DIRECT");
    }

    [Test]
    public async Task ScalarDeadInboundTagIsInformationalAndDoesNotThrow()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","ruleTag":"DNS-DOH","inboundTag":"dnsapp","outboundTag":"proxy"},
          {"type":"field","domain":["full:after.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            sourceInboundTags: ["tun", "socks", "http"]);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped.Single()).Contains("matches no source inbound");
        await Assert.That(converted.Lines).Contains("DOMAIN,after.test,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
    }

    [Test]
    public async Task LegacyMarkerRangeIsPlannedReplacementNotIncompleteConversion()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","domain":["full:before.test"],"outboundTag":"direct"},
          {"type":"field","ruleTag":"USER_CUSTOM_RULES_START"},
          {"type":"field","domain":["full:placeholder.test"],"outboundTag":"proxy"},
          {"type":"field","ruleTag":"USER_CUSTOM_RULES_END"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped.Single()).Contains("legacy user rules range");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
        var yaml = MihomoConfigGenerator.Generate(new(Plan(), converted));
        await Assert.That(yaml).Contains("geodata-loader: memconservative");
        await Assert.That(yaml.TrimEnd().EndsWith("'MATCH,DIRECT'")).IsTrue();
        await Assert.That(yaml).DoesNotContain("fail-safe fallback");
    }

    [Test]
    public async Task RegexEndingWithNoResolveLiteralIsNotMistakenForFlag()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","domain":["regexp:^foo,no-resolve"],"outboundTag":"direct"},
          {"type":"field","process":["regexp:^bar,no-resolve"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Lines).Contains("DOMAIN-REGEX,^foo,no-resolve,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,^bar,no-resolve,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");

        // Whitespace around a comma would be trimmed by Mihomo and change the
        // regex; such a rule is skipped fail-safe instead of silently altered.
        var spaced = XrayRuleConverter.Convert(JsonNode.Parse("""
        [{"type":"field","domain":["regexp:^a, b$"],"outboundTag":"direct"}]
        """)!.AsArray(), Remote, MihomoConfigGenerator.ProxyName);
        await Assert.That(spaced.Lines).IsEmpty();
        await Assert.That(spaced.Report.Incomplete).IsTrue();
    }

    [Test]
    public async Task RoutingScriptForcesFailSafeInsteadOfTrustingConvertedRules()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","domain":["full:scripted.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            routingScriptPresent: true);

        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped.Single()).Contains("routing.script");
        await Assert.That(converted.Lines).IsEmpty();
        await Assert.That(converted.CatchAllPolicy).IsNull();
        var yaml = MihomoConfigGenerator.Generate(new(Plan(), converted));
        await Assert.That(yaml).Contains("geodata-loader: memconservative");
        await Assert.That(yaml.TrimEnd().EndsWith("'MATCH,→ Xray'")).IsTrue();
        await Assert.That(yaml).DoesNotContain("DOMAIN,scripted.test");
    }

    [Test]
    public async Task UnsupportedFieldReasonNamesTheOffendingMatcher()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","protocol":["bittorrent"],"outboundTag":"direct"},
          {"type":"field","domain":["full:after.test"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsTrue();
        await Assert.That(converted.Report.Skipped.Single()).Contains("unsupported rule field [protocol]");
        await Assert.That(converted.CatchAllPolicy).IsNull();
    }

    [Test]
    public async Task IpRulesFollowXrayDomainStrategy()
    {
        // Explicit catch-all matches in pass 1, so Xray's IPIfNonMatch never runs
        // pass 2 for domain targets: IP rules keep no-resolve in that case.
        var withCatchAll = JsonNode.Parse("""
        [
          {"type":"field","ip":["203.0.113.0/24","geoip:private"],"outboundTag":"direct"},
          {"type":"field","domain":["full:mixed.test"],"ip":["203.0.113.1"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();
        var catchAll = XrayRuleConverter.Convert(withCatchAll, Remote, MihomoConfigGenerator.ProxyName,
            domainStrategy: "IPIfNonMatch");
        await Assert.That(catchAll.Report.Incomplete).IsFalse();
        await Assert.That(catchAll.CatchAllPolicy).IsEqualTo("DIRECT");
        await Assert.That(catchAll.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT,no-resolve");
        await Assert.That(catchAll.Lines).Contains("GEOIP,private,DIRECT,no-resolve");
        await Assert.That(catchAll.Lines).Contains("AND,((DOMAIN,mixed.test),(IP-CIDR,203.0.113.1/32,no-resolve)),DIRECT");
        await Assert.That(catchAll.Lines.Count(line => line.Contains("IP-CIDR,203.0.113.0/24", StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(catchAll.Report.Warnings.Any(warning => warning.Contains("explicit catch-all", StringComparison.Ordinal))).IsTrue();

        // Without a catch-all, pass 2 is reachable: resolving copies of all
        // IP-containing rules are appended after pass 1, in source order, before
        // the generated final MATCH (which falls back to Xray).
        var withoutCatchAll = JsonNode.Parse("""
        [
          {"type":"field","ip":["203.0.113.0/24","geoip:private"],"outboundTag":"direct"},
          {"type":"field","domain":["full:mixed.test"],"ip":["203.0.113.1"],"outboundTag":"direct"},
          {"type":"field","domain":["full:must-proxy.test"],"outboundTag":"proxy"}
        ]
        """)!.AsArray();
        var pass2 = XrayRuleConverter.Convert(withoutCatchAll, Remote, MihomoConfigGenerator.ProxyName,
            domainStrategy: "IPIfNonMatch");
        await Assert.That(pass2.Report.Incomplete).IsFalse();
        await Assert.That(pass2.CatchAllPolicy).IsNull();
        await Assert.That(pass2.Lines.SequenceEqual(new[]
        {
            "IP-CIDR,203.0.113.0/24,DIRECT,no-resolve",
            "GEOIP,private,DIRECT,no-resolve",
            "AND,((DOMAIN,mixed.test),(IP-CIDR,203.0.113.1/32,no-resolve)),DIRECT",
            "DOMAIN,must-proxy.test,→ Xray",
            "IP-CIDR,203.0.113.0/24,DIRECT",
            "GEOIP,private,DIRECT",
            "AND,((DOMAIN,mixed.test),(IP-CIDR,203.0.113.1/32)),DIRECT"
        })).IsTrue();
        await Assert.That(pass2.Report.Warnings.Any(warning => warning.Contains("second pass", StringComparison.Ordinal))).IsTrue();
        var yaml = MihomoConfigGenerator.Generate(new(Plan(), pass2));
        await Assert.That(yaml.TrimEnd().EndsWith("'MATCH,→ Xray'")).IsTrue();
        await Assert.That(yaml.IndexOf("DOMAIN,must-proxy.test", StringComparison.Ordinal))
            .IsLessThan(yaml.IndexOf("IP-CIDR,203.0.113.0/24,DIRECT'", StringComparison.Ordinal));

        // IPOnDemand resolves immediately at the IP condition; no duplicates.
        var onDemand = XrayRuleConverter.Convert(withoutCatchAll, Remote, MihomoConfigGenerator.ProxyName,
            domainStrategy: "IPOnDemand");
        await Assert.That(onDemand.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT");
        await Assert.That(onDemand.Lines).Contains("GEOIP,private,DIRECT");
        await Assert.That(onDemand.Lines).Contains("AND,((DOMAIN,mixed.test),(IP-CIDR,203.0.113.1/32)),DIRECT");
        await Assert.That(onDemand.Lines.Any(line => line.Contains("no-resolve", StringComparison.Ordinal))).IsFalse();
        await Assert.That(onDemand.Lines.Count(line => line.Contains("IP-CIDR,203.0.113.0/24", StringComparison.Ordinal))).IsEqualTo(1);

        // AsIs / unspecified: no-resolve, no duplicates.
        foreach (var strategy in new[] { null, "", "AsIs" })
        {
            var noResolve = XrayRuleConverter.Convert(withoutCatchAll, Remote, MihomoConfigGenerator.ProxyName,
                domainStrategy: strategy);
            await Assert.That(noResolve.Lines).Contains("IP-CIDR,203.0.113.0/24,DIRECT,no-resolve");
            await Assert.That(noResolve.Lines).Contains("GEOIP,private,DIRECT,no-resolve");
            await Assert.That(noResolve.Lines).Contains("AND,((DOMAIN,mixed.test),(IP-CIDR,203.0.113.1/32,no-resolve)),DIRECT");
            await Assert.That(noResolve.Lines.Count(line => line.Contains("IP-CIDR,203.0.113.0/24", StringComparison.Ordinal))).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ProcessRegexIsCaseInsensitiveByDefaultAndPreservesExplicitCaseSensitiveFlag()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","process":["regexp:^CURL$","regexp:(?-i)^curl$","path-regexp:^/usr/bin/CURL$"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,^CURL$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,(?-i)^curl$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-PATH-REGEX,^/usr/bin/CURL$,DIRECT");
    }

    [Test]
    public async Task RegexMatchersMayContainCommas()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","domain":["regexp:^a{1,2}$"],"outboundTag":"direct"},
          {"type":"field","process":["regexp:^b{1,2}$","path-regexp:^/x/[0-9]{1,2}$"],"outboundTag":"direct"},
          {"type":"field","network":"tcp,udp","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Lines).Contains("DOMAIN-REGEX,^a{1,2}$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,^b{1,2}$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-PATH-REGEX,^/x/[0-9]{1,2}$,DIRECT");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");

        // Non-regex values with commas remain ambiguous and must not be guessed.
        var ambiguous = XrayRuleConverter.Convert(JsonNode.Parse("""
        [{"type":"field","domain":["keyword:a,b"],"outboundTag":"proxy"}]
        """)!.AsArray(), Remote, MihomoConfigGenerator.ProxyName);
        await Assert.That(ambiguous.Lines).IsEmpty();
        await Assert.That(ambiguous.Report.Incomplete).IsTrue();
        await Assert.That(ambiguous.Report.Skipped.Single()).Contains("ambiguous domain matcher");
    }

    [Test]
    [Skip("Temporarily disabled: artifacts/configs/Test_12.12.2026_15.33.02.json holds 1 profile object instead of 29.")]
    public async Task RealFixtureConvertsTorrentRulesAndPassesMihomoValidationWhenAvailable()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
        var fixture = Path.Combine(root, "artifacts", "configs", "Test_12.12.2026_15.33.02.json");
        var mihomo = File.Exists(Path.Combine(root, "upstream", "mihomo", "mihomo"))
            ? Path.Combine(root, "upstream", "mihomo", "mihomo")
            : Path.Combine(root, "_ai_tmp", "bin", "mihomo");
        Skip.When(!File.Exists(fixture), "Real subscription fixture is not present in this workspace.");

        var items = XrayPayloadParser.Parse(File.ReadAllText(fixture));
        await Assert.That(items).Count().IsEqualTo(29);
        // Every profile carries its own routing array; verify conversion for all
        // of them, then validate the generated Mihomo YAML for the first profile.
        foreach (var candidate in items)
        {
            var candidateAdapted = XrayConfigAdapter.Adapt(candidate.Source,
                new AdapterOptions(2080, "u", "p", 2081, new byte[16], "hash"));
            var candidateRouting = candidate.Source["routing"] as JsonObject;
            var candidateTags = ((candidate.Source["inbounds"] as JsonArray) ?? [])
                .OfType<JsonObject>()
                .Select(inbound => inbound["tag"]?.GetValue<string>())
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag!)
                .ToList();
            var candidateConverted = XrayRuleConverter.Convert(
                candidateRouting!["rules"]!.AsArray(), candidateAdapted.Plan.MainTag,
                MihomoConfigGenerator.ProxyName, candidateAdapted.OutboundProtocols,
                candidate.UserRulesMarker,
                sourceInboundTags: candidateTags,
                domainStrategy: candidateRouting["domainStrategy"]?.GetValue<string>());
            await Assert.That(candidateConverted.Report.Incomplete).IsFalse();
            await Assert.That(candidateConverted.Report.Skipped).Count().IsEqualTo(1);
            await Assert.That(candidateConverted.Lines.Count).IsGreaterThan(200);
            await Assert.That(candidateConverted.CatchAllPolicy).IsEqualTo("DIRECT");
        }

        var item = items[0];
        var adapted = XrayConfigAdapter.Adapt(item.Source,
            new AdapterOptions(2080, "u", "p", 2081, new byte[16], "hash"));
        var routing = item.Source["routing"] as JsonObject;
        var sourceTags = ((item.Source["inbounds"] as JsonArray) ?? [])
            .OfType<JsonObject>()
            .Select(inbound => inbound["tag"]?.GetValue<string>())
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag!)
            .ToList();

        var converted = XrayRuleConverter.Convert(
            routing!["rules"]!.AsArray(), adapted.Plan.MainTag, MihomoConfigGenerator.ProxyName,
            adapted.OutboundProtocols, item.UserRulesMarker,
            sourceInboundTags: sourceTags,
            domainStrategy: routing["domainStrategy"]?.GetValue<string>());

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).Count().IsEqualTo(1);
        await Assert.That(converted.Report.Skipped[0]).Contains("inboundTag [dnsapp]");
        await Assert.That(converted.Lines.Count).IsGreaterThan(200);
        await Assert.That(converted.Lines).Contains("DST-PORT,6881-6999,DIRECT");
        await Assert.That(converted.Lines.Any(line => line.StartsWith("PROCESS-NAME-REGEX,(?i)^qbittorrent", StringComparison.Ordinal) && line.EndsWith(",DIRECT", StringComparison.Ordinal))).IsTrue();
        await Assert.That(converted.Lines.Any(line => line.StartsWith("PROCESS-NAME-REGEX,(?i)^transmission", StringComparison.Ordinal) && line.EndsWith(",DIRECT", StringComparison.Ordinal))).IsTrue();
        await Assert.That(converted.Lines.Any(line => line.StartsWith("PROCESS-NAME-REGEX,(?i)^uTorrent", StringComparison.Ordinal) && line.EndsWith(",DIRECT", StringComparison.Ordinal))).IsTrue();
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
        // Fixture uses IPIfNonMatch + explicit catch-all: pass 2 is unreachable and
        // IP/GEOIP rules keep no-resolve, as Xray does.
        await Assert.That(converted.Lines.Any(line => line.StartsWith("IP-CIDR,", StringComparison.Ordinal) && line.EndsWith(",no-resolve", StringComparison.Ordinal))).IsTrue();
        await Assert.That(converted.Lines.Any(line => line.StartsWith("GEOIP,", StringComparison.Ordinal) && line.EndsWith(",no-resolve", StringComparison.Ordinal))).IsTrue();
        await Assert.That(converted.Report.Warnings.Any(warning => warning.Contains("explicit catch-all", StringComparison.Ordinal))).IsTrue();

        var yaml = MihomoConfigGenerator.Generate(new(Plan(), converted));
        await Assert.That(yaml).Contains("geodata-loader: memconservative");
        await Assert.That(yaml.TrimEnd().EndsWith("'MATCH,DIRECT'")).IsTrue();
        await Assert.That(yaml).Contains("PROCESS-NAME,xray,DIRECT");

        Skip.When(!File.Exists(mihomo), "Mihomo binary is not installed.");
        var temp = Path.Combine(Path.GetTempPath(), $"v2flux-fixture-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(temp, yaml);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(mihomo)
            {
                ArgumentList = { "-t", "-d", Path.GetDirectoryName(mihomo)!, "-f", temp },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Assert.That(process.ExitCode).IsEqualTo(0).Because(stdout + stderr);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Test]
    public async Task P1ProcessFoldersBareNamesSugarPortCatchAllDotlessAndIpNegationConvertAndValidate()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","process":["C:/Program Files/App/","/usr/bin/","curl","curl.exe"],"outboundTag":"direct"},
          {"type":"field","domain":["dotless:pc-"],"outboundTag":"direct"},
          {"type":"field","ip":["!geoip:cn","!10.0.0.0/8","geoip:telegram"],"outboundTag":"proxy"},
          {"type":"field","ip":["!geoip:ru"],"outboundTag":"proxy"},
          {"type":"field","port":"1-65535","outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName,
            new Dictionary<string, string> { [Remote] = "vless", ["direct"] = "freedom" },
            domainStrategy: "IPIfNonMatch");

        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).IsEmpty();
        await Assert.That(converted.Lines).Contains(@"PROCESS-PATH-WILDCARD,C:\Program Files\App\*,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-PATH-WILDCARD,/usr/bin/*,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME,curl,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME,curl.exe,DIRECT");
        await Assert.That(converted.Lines).Contains("DOMAIN-REGEX,^[^.]*pc-[^.]*$,DIRECT");
        await Assert.That(converted.Lines).Contains("AND,((GEOIP,telegram,no-resolve),(AND,((NOT,((GEOIP,cn,no-resolve))),(NOT,((IP-CIDR,10.0.0.0/8,no-resolve)))))),→ Xray");
        await Assert.That(converted.Lines).Contains("AND,((OR,((IP-CIDR,0.0.0.0/0,no-resolve),(IP-CIDR6,::/0,no-resolve))),(NOT,((GEOIP,ru,no-resolve)))),→ Xray");
        await Assert.That(converted.CatchAllPolicy).IsEqualTo("DIRECT");
        // port 1-65535 is a catch-all so IPIfNonMatch must not emit pass-2 duplicates.
        await Assert.That(converted.Lines.Any(line => line.Contains("pass 2", StringComparison.Ordinal))).IsFalse();

        // With IPOnDemand (resolveIpForRules = true), negated IP matcher stays plain NOT without literal-IP guard.
        var onDemand = XrayRuleConverter.Convert(
            JsonNode.Parse("""[{"type":"field","ip":["!geoip:ru"],"outboundTag":"proxy"}]""")!.AsArray(),
            Remote, MihomoConfigGenerator.ProxyName,
            new Dictionary<string, string> { [Remote] = "vless" },
            domainStrategy: "IPOnDemand");
        await Assert.That(onDemand.Lines).Contains("NOT,((GEOIP,ru)),→ Xray");

        // Xray runtime sugar (self/, xray/) and invalid dotless containing '.' stay fail-safe.
        foreach (var bad in new[]
        {
            """[{"type":"field","process":["self/"],"outboundTag":"direct"}]""",
            """[{"type":"field","process":["xray/"],"outboundTag":"direct"}]""",
            """[{"type":"field","domain":["dotless:a.b"],"outboundTag":"direct"}]""",
            """[{"type":"field","ip":["!!geoip:cn"],"outboundTag":"direct"}]""",
            """[{"type":"field","ip":["!"],"outboundTag":"direct"}]""",
        })
        {
            var rejected = XrayRuleConverter.Convert(JsonNode.Parse(bad)!.AsArray(), Remote, MihomoConfigGenerator.ProxyName);
            await Assert.That(rejected.Report.Incomplete).IsTrue();
            await Assert.That(rejected.Lines).IsEmpty();
        }

        // Validate generated Mihomo YAML against live mihomo binary when available.
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
        var mihomo = File.Exists(Path.Combine(root, "upstream", "mihomo", "mihomo"))
            ? Path.Combine(root, "upstream", "mihomo", "mihomo")
            : Path.Combine(root, "_ai_tmp", "bin", "mihomo");
        Skip.When(!File.Exists(mihomo), "Mihomo binary is not installed.");
        var yaml = MihomoConfigGenerator.Generate(new(Plan(), converted));
        await Assert.That(yaml).Contains("geodata-loader: memconservative");
        var temp = Path.Combine(Path.GetTempPath(), $"v2flux-p1-{Guid.NewGuid():N}.yaml");
        await File.WriteAllTextAsync(temp, yaml);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(mihomo)
            {
                ArgumentList = { "-t", "-d", Path.GetDirectoryName(mihomo)!, "-f", temp },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            })!;
            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Assert.That(process.ExitCode).IsEqualTo(0).Because(stdout + stderr + "\n" + yaml);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    [Test]
    public async Task P2SourcePortSourceIpExtGeoAndExampleFileConvertAndValidate()
    {
        var protocols = new Dictionary<string, string> { [Remote] = "vless", ["direct"] = "freedom", ["block"] = "blackhole" };
        var rules = JsonNode.Parse("""
        [
          {"type":"field","sourcePort":"10000-20000,53","outboundTag":"direct"},
          {"type":"field","sourcePort":8080,"outboundTag":"direct"},
          {"type":"field","sourceIP":["192.168.1.0/24","2001:db8::/32","geoip:private","!ext:geoip.dat:cn"],"outboundTag":"direct"},
          {"type":"field","source":["10.0.0.0/8"],"outboundTag":"direct"},
          {"type":"field","domain":["ext:geosite.dat:private","geosite:google@cn"],"ip":["ext:geoip.dat:private"],"outboundTag":"direct"},
          {"type":"field","sourcePort":"1-65535","outboundTag":"proxy"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, Remote, MihomoConfigGenerator.ProxyName, protocols);
        await Assert.That(converted.Report.Incomplete).IsFalse();
        await Assert.That(converted.Report.Skipped).IsEmpty();
        await Assert.That(converted.Lines).Contains("SRC-PORT,10000-20000,DIRECT");
        await Assert.That(converted.Lines).Contains("SRC-PORT,53,DIRECT");
        await Assert.That(converted.Lines).Contains("SRC-PORT,8080,DIRECT");
        await Assert.That(converted.Lines).Contains("AND,((OR,((SRC-IP-CIDR,192.168.1.0/24),(SRC-IP-CIDR,2001:db8::/32),(SRC-GEOIP,private))),(NOT,((SRC-GEOIP,cn)))),DIRECT");
        await Assert.That(converted.Lines).Contains("SRC-IP-CIDR,10.0.0.0/8,DIRECT");
        await Assert.That(converted.Lines).Contains("AND,((OR,((GEOSITE,private),(GEOSITE,google@cn))),(GEOIP,private,no-resolve)),DIRECT");
        await Assert.That(converted.Lines.Any(l => l.Contains("SRC-IP-CIDR", StringComparison.Ordinal) && l.Contains("no-resolve", StringComparison.Ordinal))).IsFalse();
        await Assert.That(converted.Lines.Any(l => l.Contains("SRC-GEOIP", StringComparison.Ordinal) && l.Contains("no-resolve", StringComparison.Ordinal))).IsFalse();
        await Assert.That(converted.CatchAllPolicy).IsEqualTo(MihomoConfigGenerator.ProxyName);

        // Duplicate source + sourceIP alias and arbitrary ext: files stay fail-safe.
        foreach (var bad in new[]
        {
            """[{"type":"field","source":["10.0.0.0/8"],"sourceIP":["192.168.0.0/16"],"outboundTag":"direct"}]""",
            """[{"type":"field","domain":["ext:custom.dat:tag"],"outboundTag":"direct"}]""",
            """[{"type":"field","ip":["ext:custom.dat:tag"],"outboundTag":"direct"}]""",
            """[{"type":"field","sourceIP":["ext:custom.dat:tag"],"outboundTag":"direct"}]""",
        })
        {
            var rejected = XrayRuleConverter.Convert(JsonNode.Parse(bad)!.AsArray(), Remote, MihomoConfigGenerator.ProxyName, protocols);
            await Assert.That(rejected.Report.Incomplete).IsTrue();
            await Assert.That(rejected.Lines).IsEmpty();
        }

        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../"));
        var mihomo = File.Exists(Path.Combine(root, "upstream", "mihomo", "mihomo"))
            ? Path.Combine(root, "upstream", "mihomo", "mihomo")
            : Path.Combine(root, "_ai_tmp", "bin", "mihomo");
        var examplePath = Path.Combine(root, "docs", "examples", "v2flux-xray-routing.example.json");
        ConvertedRules? exampleConverted = null;
        if (File.Exists(examplePath))
        {
            var exampleRoot = JsonNode.Parse(await File.ReadAllTextAsync(examplePath))!.AsObject();
            var exampleRouting = exampleRoot["routing"]!.AsObject();
            var exampleRules = exampleRouting["rules"]!.AsArray();
            exampleConverted = XrayRuleConverter.Convert(exampleRules, Remote, MihomoConfigGenerator.ProxyName,
                protocols, domainStrategy: exampleRouting["domainStrategy"]?.GetValue<string>());
            await Assert.That(exampleConverted.Report.Incomplete).IsFalse();
            await Assert.That(exampleConverted.Report.Skipped).IsEmpty();
            await Assert.That(exampleConverted.Lines).Contains(XrayRuleConverter.UserUpRulesInsertion);
            await Assert.That(exampleConverted.Lines).Contains(XrayRuleConverter.UserDownRulesInsertion);
            await Assert.That(exampleConverted.CatchAllPolicy).IsEqualTo(MihomoConfigGenerator.ProxyName);
            var exampleYaml = MihomoConfigGenerator.Generate(new(Plan(), exampleConverted));
            var expectedRulePrefixes = new[]
            {
                "DOMAIN,",
                "DOMAIN-SUFFIX,",
                "DOMAIN-KEYWORD,",
                "DOMAIN-REGEX,",
                "GEOSITE,",
                "IP-CIDR,",
                "IP-CIDR6,",
                "GEOIP,",
                "SRC-IP-CIDR,",
                "SRC-GEOIP,",
                "DST-PORT,",
                "SRC-PORT,",
                "NETWORK,",
                "PROCESS-NAME,",
                "PROCESS-NAME-WILDCARD,",
                "PROCESS-NAME-REGEX,",
                "PROCESS-PATH,",
                "PROCESS-PATH-WILDCARD,",
                "PROCESS-PATH-REGEX,",
                "NOT,((",
                "AND,((",
                "OR,((",
                "MATCH,",
            };
            foreach (var prefix in expectedRulePrefixes)
            {
                await Assert.That(exampleYaml).Contains(prefix);
            }
        }

        Skip.When(!File.Exists(mihomo), "Mihomo binary is not installed.");
        foreach (var (label, target) in new[] { ("p2", converted), ("example", exampleConverted) })
        {
            if (target is null) continue;
            var yaml = MihomoConfigGenerator.Generate(new(Plan(), target));
            var temp = Path.Combine(Path.GetTempPath(), $"v2flux-{label}-{Guid.NewGuid():N}.yaml");
            await File.WriteAllTextAsync(temp, yaml);
            try
            {
                using var process = Process.Start(new ProcessStartInfo(mihomo)
                {
                    ArgumentList = { "-t", "-d", Path.GetDirectoryName(mihomo)!, "-f", temp },
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                })!;
                var stdout = await process.StandardOutput.ReadToEndAsync();
                var stderr = await process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                await Assert.That(process.ExitCode).IsEqualTo(0).Because($"[{label}] {stdout}{stderr}\n{yaml}");
            }
            finally
            {
                File.Delete(temp);
            }
        }
    }

    private static BridgePlan Plan() => new(2080, "u", "p", 2081,
        Convert.ToBase64String(Enumerable.Range(1, 16).Select(x => (byte)x).ToArray()),
        "proxy", "vless", "hash");
}
