using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class ManagedPlanHeaderSanitizationTests
{
    [Test]
    public async Task SanitizeHeaderValueStripsNewlinesAndControlCharacters()
    {
        const string malicious = "My Route\nmode: direct\r\nallow-lan: true\u2028proxy-groups:\u2029- evil\u0085\0end";
        var sanitized = ManagedPlanService.SanitizeHeaderValue(malicious);

        await Assert.That(sanitized).DoesNotContain("\n");
        await Assert.That(sanitized).DoesNotContain("\r");
        await Assert.That(sanitized).DoesNotContain("\u2028");
        await Assert.That(sanitized).DoesNotContain("\u2029");
        await Assert.That(sanitized).DoesNotContain("\u0085");
        await Assert.That(sanitized).DoesNotContain("\x00");
        await Assert.That(sanitized).IsEqualTo("My Route mode: direct allow-lan: true proxy-groups: - evil end");
    }

    [Test]
    public async Task SanitizeHeaderValueFallsBackToUnknownWhenEmptyOrControlOnly()
    {
        await Assert.That(ManagedPlanService.SanitizeHeaderValue(null)).IsEqualTo("unknown");
        await Assert.That(ManagedPlanService.SanitizeHeaderValue("  \r\n\u2028  ")).IsEqualTo("unknown");
    }

    [Test]
    public async Task GeneratedYamlWithSanitizedHeaderRemainsValidWithoutInjectedKeys()
    {
        var plan = new BridgePlan(
            BridgePort: 10910,
            BridgeUser: "u",
            BridgePass: "p",
            ProtectPort: 10911,
            ProtectKeyBase64: Convert.ToBase64String(new byte[16]),
            MainTag: "proxy",
            MainProtocol: "vless",
            SourceHash: "hdr-test",
            DirectInterface: "eth0");
        var input = new MihomoGenerationInput(
            plan,
            new ConvertedRules(["DOMAIN,ok.example,→ Xray"], new ConversionReport()),
            [],
            MihomoMode.Rule,
            ControllerPort: 19091);

        var body = MihomoConfigGenerator.Generate(input, out var expectedCount);
        var sanitized = ManagedPlanService.SanitizeHeaderValue("Route\nallow-lan: true\r\nmode: direct\u2028evil");
        var finalYaml = $"# routing: {sanitized}\n" + body;

        var actualCount = MihomoConfigGenerator.ValidateYaml(finalYaml);
        await Assert.That(actualCount).IsEqualTo(expectedCount);
        await Assert.That(finalYaml).DoesNotContain("\nallow-lan: true");
        await Assert.That(finalYaml).DoesNotContain("\nmode: direct");
        await Assert.That(finalYaml.Split('\n')[0]).StartsWith("# routing: Route allow-lan: true mode: direct evil");
    }
}
