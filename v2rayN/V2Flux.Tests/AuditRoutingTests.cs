using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using ServiceLib.V2Flux.Security;
using V2Flux.Core;
using V2Flux.Diagnostics;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class AuditRoutingTests
{
    private static PlanState NewState() => new()
    {
        Plan = new BridgePlan(12001, "user", "pass", 12002, Convert.ToBase64String(new byte[16]), "proxy", "vless", "source")
    };

    [Test]
    public async Task NegativeRangeRestrictsBothPositivesAndPassTwoPrecedesDownMarker()
    {
        var rules = JsonNode.Parse("""
        [
          {"ip":["10.0.0.0/8","192.0.2.0/24","!10.1.0.0/16"],"outboundTag":"direct"},
          {"ruleTag":"USER_DOWN_RULES"},
          {"domain":["full:tail.test"],"outboundTag":"proxy"}
        ]
        """)!.AsArray();
        var result = XrayRuleConverter.Convert(rules, "proxy", MihomoConfigGenerator.ProxyName, domainStrategy:"IPIfNonMatch");
        const string second = "AND,((OR,((IP-CIDR,10.0.0.0/8),(IP-CIDR,192.0.2.0/24))),(NOT,((IP-CIDR,10.1.0.0/16)))),DIRECT";
        var index = result.Lines.IndexOf(second);
        await Assert.That(index >= 0 && index < result.Lines.IndexOf(XrayRuleConverter.UserDownRulesInsertion)).IsTrue();
        await Assert.That(result.Lines).Contains("DOMAIN,tail.test,→ Xray");
    }

    [Test]
    public async Task OnlyActiveRulesAndOptionsChangeKey()
    {
        var state = NewState();
        UserRule[] changed = [new("DOMAIN", "example.test", "DIRECT")];
        string Key(MihomoMode mode, UserRule[] normal, UserRule[] global, bool reject = true)
            => ManagedConfigInputs.ComputeSemanticHash(state, mode, new(), "xray", normal, global, reject);

        var rule = Key(MihomoMode.Rule, [], []);
        var all = Key(MihomoMode.Global, [], []);
        await Assert.That(Key(MihomoMode.Rule, [], changed, false)).IsEqualTo(rule);
        await Assert.That(Key(MihomoMode.Rule, changed, [])).IsNotEqualTo(rule);
        await Assert.That(Key(MihomoMode.Global, changed, [])).IsEqualTo(all);
        await Assert.That(Key(MihomoMode.Global, [], changed)).IsNotEqualTo(all);
        await Assert.That(Key(MihomoMode.Global, [], [], false)).IsNotEqualTo(all);
    }

    [Test]
    public async Task FailedLookupsNeverExposeUnrelatedPlans()
    {
        var store = new PlanStore();
        var state = NewState();
        store.Set("main", "pre", state);
        store.MarkPrepared(state);
        await Assert.That(!store.TryGet("other", out var x) && x is null).IsTrue();
        await Assert.That(!store.TryGet(42, out var y) && y is null).IsTrue();
        await Assert.That(!store.TryPromote("pre", 12001, out var z) && z is null).IsTrue();
    }

    [Test]
    public async Task LegacyArraysWarnWithoutValues()
    {
        var source = JsonNode.Parse("""
        {"outbounds":[{"protocol":"vless","tag":"proxy","settings":{"vnext":[
        {"address":"example.test","users":[{"id":"one"},{"id":"two"}]}, {"address":"omitted.test"}]}}]}
        """)!.AsObject();
        var result = XrayConfigAdapter.Adapt(source, new(12001, "u", "p", 12002, new byte[16]));
        var warnings = string.Join(" ", result.Warnings);
        await Assert.That(warnings).Contains("additional entries");
        await Assert.That(warnings).Contains("additional users");
        await Assert.That(warnings).DoesNotContain("omitted.test");
    }

    [Test]
    public async Task DiagnosticNamesAreNotAnArbitraryTokenBypass()
    {
        var clean = DiagnosticSanitizer.Sanitize("InvalidOperationException NetworkInterfaceWatcher abcdefghijklmnopException");
        await Assert.That(clean.Text).IsEqualTo("InvalidOperationException NetworkInterfaceWatcher <key>");
        await Assert.That(clean.KeyCount).IsEqualTo(1);
    }

    [Test]
    public async Task LinuxPeerCredentialArchitectureIsExplicit()
    {
        if (!OperatingSystem.IsLinux()) return;
        await Assert.That(LinuxAppBoundBrokerServer.SupportsPeerCredentials(Architecture.X64)).IsTrue();
        await Assert.That(LinuxAppBoundBrokerServer.SupportsPeerCredentials(Architecture.Arm64)).IsTrue();
        await Assert.That(LinuxAppBoundBrokerServer.SupportsPeerCredentials(Architecture.S390x)).IsFalse();
    }

    [Test]
    public async Task NamedProxyRoundTripsAndAmbiguousProcessPathIsRejected()
    {
        const string line = "DOMAIN,example.test,Custom";
        await Assert.That(UserRulesDocument.Parse(line, "Custom").Single().Rule!.Policy).IsEqualTo("PROXY");
        await Assert.That(UserRuleTextParser.Parse(line, "Custom").Single().Policy).IsEqualTo("Custom");
        var rejected = false;
        try { MihomoConfigGenerator.Generate(new(NewState().Plan, new([], new()), XrayProcessPath: "/opt/a,b/xray")); }
        catch (ArgumentException ex) when (ex.Message.Contains("comma")) { rejected = true; }
        await Assert.That(rejected).IsTrue();
    }
}
