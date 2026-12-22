using System.Globalization;
using System.Text.Json.Nodes;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Diagnostics;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class PrivacyCanaryTests
{
    private const string CanaryUuid = "11111111-2222-3333-4444-555555555555";
    private const string CanaryPassword = "canary-bridge-password-987654";
    private const string CanarySecret = "canary-controller-secret-456789";
    private const string CanarySubUrl = "https://sub.example.test/api/v1/client/subscribe?token=canaryTokenValue999";

    [Test]
    public async Task CanarySecretsAreRedactedAcrossLogControllerArchiveAndDiagnosticSurfaces()
    {
        var sample =
            $"Authorization: Bearer {CanarySecret}\n" +
            $"password={CanaryPassword}\n" +
            $"uuid={CanaryUuid}\n" +
            $"url={CanarySubUrl}\n";

        var redactedLog = LogRedactor.Redact(sample);
        var redactedStack = LogRedactor.Redact($"at Foo.Bar() {sample}", preserveTypeNames: true);
        var controllerError = ClashApiManager.SanitizeControllerError(sample, CanarySecret);
        var diagnostic = DiagnosticSanitizer.Sanitize(sample).Text;
        var archive = ConfigArchiveService.SanitizeArchiveContent(
            "mihomo",
            $"secret: {CanarySecret}\npassword: {CanaryPassword}\nuuid: {CanaryUuid}\n");

        foreach (var surface in new[] { redactedLog, redactedStack, controllerError, diagnostic, archive })
        {
            await Assert.That(surface).DoesNotContain(CanarySecret);
            await Assert.That(surface).DoesNotContain(CanaryPassword);
            await Assert.That(surface).DoesNotContain(CanaryUuid);
        }
        await Assert.That(diagnostic).DoesNotContain("canaryTokenValue999");
        await Assert.That(redactedLog).DoesNotContain("canaryTokenValue999");
    }

    [Test]
    public async Task GenerationPipelineIsDeterministicForFixedBridgePlan()
    {
        const string sourceJson = """
        {
          "inbounds": [{"tag": "socks-in", "protocol": "socks", "port": 10808}],
          "outbounds": [
            {"tag": "proxy", "protocol": "vless", "settings": {"vnext": [{"address": "edge.example.test", "port": 443, "users": [{"id": "11111111-2222-3333-4444-555555555555"}]}]}},
            {"tag": "direct", "protocol": "freedom"}
          ],
          "routing": {
            "domainStrategy": "AsIs",
            "rules": [
              {"type": "field", "domain": ["domain:example.org"], "outboundTag": "direct"}
            ]
          }
        }
        """;

        var protectKey = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        var options = new AdapterOptions(2080, "user-fixed", "pass-fixed", 2081, protectKey, "fixed-hash");
        var userRules = UserRuleTextParser.Parse("DOMAIN,custom.example.org,PROXY", MihomoConfigGenerator.ProxyName);
        var tun = new TunSettings(Stack: "mixed", StrictRoute: true, Mtu: 9000, Device: "v2flux_tun", AutoRoute: true, IPv6: false);

        (string XrayJson, string MihomoYaml) BuildOnce()
        {
            var source = JsonNode.Parse(sourceJson)!.AsObject();
            var adapted = XrayConfigAdapter.Adapt(source, options);
            var converted = XrayRuleConverter.Convert(
                source["routing"]!["rules"]!.AsArray(),
                adapted.Plan.MainTag,
                MihomoConfigGenerator.ProxyName);
            var input = new MihomoGenerationInput(
                adapted.Plan,
                converted,
                userRules,
                MihomoMode.Rule,
                tun,
                ["edge.example.test"],
                ControllerPort: 9090,
                XrayProcessPath: "/usr/bin/xray",
                ControllerSecret: "fixed-secret");
            return (adapted.Config.ToJsonString(), MihomoConfigGenerator.Generate(input));
        }

        var first = BuildOnce();
        var second = BuildOnce();

        await Assert.That(first.XrayJson).IsEqualTo(second.XrayJson);
        await Assert.That(first.MihomoYaml).IsEqualTo(second.MihomoYaml);
    }

    [Test]
    public async Task V2FluxTextProvidesDistinctEnglishAndRussianResources()
    {
        var keys = new[]
        {
            nameof(V2FluxText.HotReloadNotRunning),
            nameof(V2FluxText.HotReloadNoController),
            nameof(V2FluxText.HotReloadTunChanged),
            nameof(V2FluxText.HotReloadBuildFailed),
            nameof(V2FluxText.HotReloadPlanChanged),
            nameof(V2FluxText.HotReloadRulesNotConfirmed),
            nameof(V2FluxText.DiagSafetyFailed),
            nameof(V2FluxText.DiagCreated),
            nameof(V2FluxText.DiagFailed),
            nameof(V2FluxText.DiagSanitizedHeader),
            nameof(V2FluxText.KillSwitchHardArmed),
            nameof(V2FluxText.KillSwitchCleanupPending),
            nameof(V2FluxText.KillSwitchOff),
            nameof(V2FluxText.KillSwitchHardOn),
            nameof(V2FluxText.KillSwitchSoftOn),
            nameof(V2FluxText.TunBusyEnabling),
            nameof(V2FluxText.TunBusyDisabling),
            nameof(V2FluxText.TunDisableConfirm),
            nameof(V2FluxText.TunDisableFailed),
            nameof(V2FluxText.TunDisabled),
            nameof(V2FluxText.TunEnabled),
            nameof(V2FluxText.TunEnableSaveFailed),
            nameof(V2FluxText.TunEnableRestoreFailed),
            nameof(V2FluxText.TunEnablePrivilegesDenied),
            nameof(V2FluxText.TunStartupPrivilegesDenied),
        };

        var sharedTerms = new HashSet<string>
        {
            nameof(V2FluxText.KillSwitchOff),
            nameof(V2FluxText.KillSwitchHardOn),
            nameof(V2FluxText.KillSwitchSoftOn),
        };
        var en = CultureInfo.GetCultureInfo("en-US");
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        foreach (var key in keys)
        {
            var enText = V2FluxText.Get(key, en);
            var ruText = V2FluxText.Get(key, ru);
            await Assert.That(enText).IsNotEqualTo(key);
            await Assert.That(ruText).IsNotEqualTo(key);
            if (!sharedTerms.Contains(key))
            {
                await Assert.That(enText).IsNotEqualTo(ruText);
            }
        }
    }
}
