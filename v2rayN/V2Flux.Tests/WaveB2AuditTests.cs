using ServiceLib.V2Flux.Security;
using V2Flux.Core;
using V2Flux.Integration;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

public class WaveB2AuditTests
{
    [Test]
    [Arguments("DOTNET_ROOT=/tmp/dotnet\0")]
    [Arguments("DOTNET_DEPS_FILE=/tmp/app.deps.json\0")]
    [Arguments("CORECLR_PROFILER_PATH=/tmp/prof.so\0")]
    [Arguments("DOTNET_PROFILER_PATH=/tmp/prof.so\0")]
    [Arguments("LD_DYNAMIC_WEAK=1\0")]
    [Arguments("GCONV_PATH=/tmp/gconv\0")]
    public async Task LinuxBrokerRejectsExtendedUnsafeEnvVars(string environ)
    {
        if (!OperatingSystem.IsLinux()) return;
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment(environ)).IsTrue();
    }

    [Test]
    public async Task ConfigSecretMaskerMasksExtendedJsonSecretKeys()
    {
        var json = """
        {
          "token": "tok-secret-1",
          "apikey": "ak-secret-2",
          "api_key": "ak-secret-3",
          "api-key": "ak-secret-4",
          "authorization": "Bearer abc-secret-5",
          "auth-str": "as-secret-6",
          "obfs-password": "obfs-secret-7",
          "secret-key": "sk-secret-8",
          "cookie": "sid=cookie-secret-9",
          "seed": "seed-secret-10"
        }
        """;

        var masked = ConfigSecretMasker.MaskJsonForArchive(json);
        foreach (var marker in new[]
        {
            "tok-secret-1", "ak-secret-2", "ak-secret-3", "ak-secret-4", "abc-secret-5",
            "as-secret-6", "obfs-secret-7", "sk-secret-8", "cookie-secret-9", "seed-secret-10"
        })
        {
            await Assert.That(masked).DoesNotContain(marker);
        }
    }

    [Test]
    public async Task WfpDropRateLimiterRetainsActiveCooldownsWhenAtCapacity()
    {
        var limiter = new WfpDropRateLimiter(TimeSpan.FromSeconds(30), maxEntries: 3);
        var t0 = DateTimeOffset.UtcNow;

        await Assert.That(limiter.TryAccept("app-a", t0)).IsTrue();
        await Assert.That(limiter.TryAccept("app-b", t0.AddSeconds(1))).IsTrue();
        await Assert.That(limiter.TryAccept("app-c", t0.AddSeconds(2))).IsTrue();

        // Adding a 4th key evicts only the oldest ("app-a"), NOT active "app-b"/"app-c".
        await Assert.That(limiter.TryAccept("app-d", t0.AddSeconds(3))).IsTrue();
        await Assert.That(limiter.TryAccept("app-b", t0.AddSeconds(4))).IsFalse();
        await Assert.That(limiter.TryAccept("app-c", t0.AddSeconds(4))).IsFalse();
    }

    [Test]
    public async Task UserRulesDocumentRejectsWildcardsInDomainAndDomainSuffix()
    {
        await Assert.That(UserRulesDocument.Validate(new UserRule("DOMAIN", "*.example.com", "PROXY"))).IsNotNull();
        await Assert.That(UserRulesDocument.Validate(new UserRule("DOMAIN-SUFFIX", "*.example.com", "DIRECT"))).IsNotNull();
        await Assert.That(UserRulesDocument.Validate(new UserRule("DOMAIN-SUFFIX", "example.com", "DIRECT"))).IsNull();
    }
}
