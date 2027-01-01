using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using V2Flux.Core;
using V2Flux.Guard;

namespace V2Flux.Tests;

public sealed class MandatoryGuardTests
{
    private static BridgePlan Plan() => new(
        2080, "user", "pass", 2081,
        Convert.ToBase64String(Enumerable.Range(1, 16).Select(i => (byte)i).ToArray()),
        "main", "vless", "hash");

    private static ConvertedRules EmptyRules() => new([], new ConversionReport());

    [Test]
    public async Task RegexConversionIsCaseInsensitiveByDefaultAndPreservesExplicitCaseSensitive()
    {
        var rules = JsonNode.Parse("""
        [
          {"type":"field","domain":["regexp:^Example\\.COM$","regexp:(?-i)^Strict\\.COM$"],"outboundTag":"direct"},
          {"type":"field","process":["regexp:^Yandex$","path-regexp:^/opt/Yandex/","regexp:(?-i)^ExactProc$"],"outboundTag":"direct"}
        ]
        """)!.AsArray();

        var converted = XrayRuleConverter.Convert(rules, "remote", MihomoConfigGenerator.ProxyName);

        await Assert.That(converted.Lines).Contains(@"DOMAIN-REGEX,^Example\.COM$,DIRECT");
        await Assert.That(converted.Lines).Contains(@"DOMAIN-REGEX,(?-i)^Strict\.COM$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,^Yandex$,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-PATH-REGEX,^/opt/Yandex/,DIRECT");
        await Assert.That(converted.Lines).Contains("PROCESS-NAME-REGEX,(?-i)^ExactProc$,DIRECT");
    }

    [Test]
    public async Task BuiltInPathRegexesDoNotMatchUsernamesLikeMaxAndStillMatchInstallRoots()
    {
        var snapshot = GuardRegistry.Default.GetSnapshot();
        var pathRegexes = snapshot.Rules
            .Where(r => r.Kind == GuardMatchKind.ProcessPathRegex)
            .Select(r => new Regex(r.Pattern, RegexOptions.IgnoreCase))
            .ToList();

        await Assert.That(pathRegexes.Count).IsGreaterThan(0);

        // False positive regression: username "Max", "Vk", or "Yandex" must NOT match Discord in AppData.
        string[] shouldNotMatch =
        [
            @"C:\Users\Max\AppData\Local\Discord\Discord.exe",
            @"C:\Users\Vk\AppData\Roaming\Telegram Desktop\Telegram.exe",
            @"C:\Users\Yandex\AppData\Local\Google\Chrome\Application\chrome.exe"
        ];
        foreach (var path in shouldNotMatch)
        {
            await Assert.That(pathRegexes.Any(rx => rx.IsMatch(path))).IsFalse();
        }

        // True positives: anchored installation paths must still match.
        string[] shouldMatch =
        [
            @"C:\Users\Max\AppData\Roaming\MAX\max-service\max-service.exe",
            @"C:\Users\Alice\AppData\Local\Yandex\YandexBrowser\Application\browser.exe",
            @"C:\Program Files (x86)\Yandex\Punto Switcher\punto.exe",
            @"C:\Users\Bob\AppData\Local\GameCenter\GameCenter.exe",
            @"/opt/yandex/yandex-browser/yandex-browser",
            @"/Applications/Yandex.app/Contents/MacOS/Yandex"
        ];
        foreach (var path in shouldMatch)
        {
            await Assert.That(pathRegexes.Any(rx => rx.IsMatch(path))).IsTrue();
        }
    }

    [Test]
    public async Task ManifestSupportsMultiKeyRotationAndDisabledRuleIdsSuppression()
    {
        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var backup = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["k1"] = Convert.ToBase64String(primary.ExportSubjectPublicKeyInfo()),
            ["k2"] = Convert.ToBase64String(backup.ExportSubjectPublicKeyInfo())
        };
        var verifier = new EcdsaManifestSignatureVerifier(keys);

        var updatedAt = DateTimeOffset.UtcNow;
        var payload = new GuardManifestPayload(
            Rules: [new("m:1", "extra", nameof(GuardMatchKind.DomainSuffix), "extra.test", nameof(GuardAction.Direct))],
            DisabledRuleIds: ["builtin:tel-proc:mracsvc"],
            Version: "3.0.0",
            UpdatedAt: updatedAt);
        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var backupSig = backup.SignData(payloadBytes, HashAlgorithmName.SHA256);

        await Assert.That(verifier.Verify(payloadBytes, backupSig, "k2")).IsTrue();
        await Assert.That(verifier.Verify(payloadBytes, backupSig, "unknown")).IsFalse();
        await Assert.That(verifier.Verify(payloadBytes, backupSig, "k1")).IsFalse();

        var envelope = JsonSerializer.Serialize(new SignedGuardManifestEnvelope(
            "3.0.0",
            updatedAt,
            Convert.ToBase64String(payloadBytes),
            Convert.ToBase64String(backupSig),
            KeyId: "k2"));

        var tmpCache = Path.Combine(Path.GetTempPath(), $"v2flux-guard-sup-{Guid.NewGuid():N}.json");
        try
        {
            var registry = new GuardRegistry(registerBuiltIn: true);
            await Assert.That(registry.GetSnapshot().Rules.Any(r => r.Id == "builtin:tel-proc:mracsvc")).IsTrue();

            var service = new GuardManifestService(registry, tmpCache, "https://invalid.example/manifest.json", verifier, (_, _) => Task.FromResult(envelope));
            registry.Register(service);

            await Assert.That(await service.RefreshAsync()).IsTrue();
            var snap = registry.GetSnapshot();
            await Assert.That(snap.Rules.Any(r => r.Id == "builtin:tel-proc:mracsvc")).IsFalse();
            await Assert.That(snap.Rules.Any(r => r.Pattern == "extra.test")).IsTrue();
        }
        finally
        {
            if (File.Exists(tmpCache)) File.Delete(tmpCache);
        }
    }

    [Test]
    public async Task NormalizeProcessPathPreservesWindowsBackslashes()
    {
        var windowsPath = @"C:\Users\Max\AppData\Local\CustomApp\app.exe";
        await Assert.That(RuleValueUtil.NormalizeProcessPath(windowsPath)).IsEqualTo(windowsPath);
        await Assert.That(RuleValueUtil.NormalizeProcessPath(@"C:/Users/Max/AppData/Local/CustomApp/app.exe")).IsEqualTo(windowsPath);
    }

    [Test]
    public async Task ProcessSignatureGuardClearCacheAndDisposeAreSafe()
    {
        var registry = new GuardRegistry(registerBuiltIn: false);
        registry.Register(new StubProvider("pub", 100, new([], [], [new("TestPub", GuardAction.Direct, "test")])));
        var calls = 0;
        var reloadInvoked = 0;
        var guard = new ProcessSignatureGuardService(
            registry,
            new GuardHitLog(10),
            new StubInspector(_ =>
            {
                Interlocked.Increment(ref calls);
                return "CN=Other";
            }),
            () =>
            {
                Interlocked.Increment(ref reloadInvoked);
                return Task.CompletedTask;
            });

        var tempFile = Path.Combine(Path.GetTempPath(), $"v2flux-sig-test-{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(tempFile, [1, 2, 3]);
        try
        {
            guard.InspectPaths([tempFile]);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(guard.CacheCount).IsEqualTo(1);

            guard.ClearCache();
            await Assert.That(guard.CacheCount).IsEqualTo(0);

            guard.InspectPaths([tempFile]);
            await Assert.That(calls).IsEqualTo(2);

            // Disposing twice must not throw ObjectDisposedException.
            guard.Dispose();
            guard.Dispose();
            await Assert.That(reloadInvoked).IsEqualTo(0);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Test]
    public async Task GuardRegistrySupportsCustomProvidersPriorityAndRejectWinsDeduplication()
    {
        var registry = new GuardRegistry(registerBuiltIn: false);
        registry.Register(new StubProvider("low", 200, new(
            [new("low:1", "custom", GuardMatchKind.DomainSuffix, "example.test", GuardAction.Direct)],
            [new("+.example.test", GuardDnsTargets.DirectDnsSentinel)],
            [new("ExampleCorp", GuardAction.Direct, "custom")])));
        registry.Register(new StubProvider("high", 50, new(
            [new("high:1", "telemetry", GuardMatchKind.DomainSuffix, "example.test", GuardAction.Reject)],
            [new("+.example.test", GuardDnsTargets.Refused)],
            [])));

        var snapshot = registry.GetSnapshot();
        await Assert.That(snapshot.Rules.Count).IsEqualTo(1);
        await Assert.That(snapshot.Rules[0].Action).IsEqualTo(GuardAction.Reject);
        await Assert.That(snapshot.Publishers.Count).IsEqualTo(1);
    }

    [Test]
    public async Task MandatoryGuardRulesAppearBeforeGlobalAndUserRulesAndEmitDnsPolicy()
    {
        var registry = new GuardRegistry(registerBuiltIn: true);
        var snapshot = registry.GetSnapshot();
        var userRules = new[] { new UserRule("DOMAIN-SUFFIX", "mc.yandex.ru", MihomoConfigGenerator.ProxyName) };

        var ruleYaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            Plan(),
            EmptyRules(),
            UserRules: userRules,
            Mode: MihomoMode.Rule,
            Tun: new TunSettings(DirectDnsForDirectRules: true),
            Guard: snapshot));

        var guardStart = ruleYaml.IndexOf("#region v2Flux mandatory guard rules", StringComparison.Ordinal);
        var guardEnd = ruleYaml.IndexOf("#endregion v2Flux mandatory guard rules", StringComparison.Ordinal);
        var userStart = ruleYaml.IndexOf("#region v2Flux user rules", StringComparison.Ordinal);
        await Assert.That(guardStart).IsGreaterThan(0);
        await Assert.That(guardEnd).IsGreaterThan(guardStart);
        await Assert.That(userStart).IsGreaterThan(guardEnd);
        await Assert.That(ruleYaml).Contains("DOMAIN-SUFFIX,mc.yandex.ru,REJECT");
        await Assert.That(ruleYaml).Contains("GEOSITE,yandex,DIRECT");
        await Assert.That(ruleYaml).Contains("GEOSITE,mailru-group,DIRECT");
        await Assert.That(ruleYaml).Contains("PROCESS-NAME-REGEX,^mracsvc(?:\\.exe)?$,REJECT");
        await Assert.That(ruleYaml).Contains("nameserver-policy:");
        await Assert.That(ruleYaml).Contains("'+.mc.yandex.ru': 'rcode://refused'");
        await Assert.That(ruleYaml).Contains("'geosite:yandex': 'system'");
        await Assert.That(ruleYaml).Contains("'geosite:mailru-group': 'system'");

        // Also active in Global mode and DirectDnsForDirectRules=false switches DIRECT_DNS to proxy DoH.
        var globalYaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            Plan(),
            EmptyRules(),
            Mode: MihomoMode.Global,
            Tun: new TunSettings(DirectDnsForDirectRules: false),
            GlobalUserRules: [new UserRule("GEOSITE", "category-ru", "DIRECT")],
            Guard: snapshot));

        var gGuardStart = globalYaml.IndexOf("#region v2Flux mandatory guard rules", StringComparison.Ordinal);
        var gUserStart = globalYaml.IndexOf("#region v2Flux global rules", StringComparison.Ordinal);
        await Assert.That(gGuardStart).IsGreaterThan(0);
        await Assert.That(gUserStart).IsGreaterThan(gGuardStart);
        await Assert.That(globalYaml).Contains("'geosite:yandex': 'https://1.1.1.1/dns-query'");
    }

    [Test]
    public async Task ManifestVerifierAcceptsValidEcdsaSignatureAndRejectsTampering()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var verifier = new EcdsaManifestSignatureVerifier(spki);

        var updatedAt = DateTimeOffset.UtcNow;
        var payload = new GuardManifestPayload(
            Rules: [new("m:1", "extra", nameof(GuardMatchKind.DomainSuffix), "extra.yandex.test", nameof(GuardAction.Direct))],
            DnsPolicies: [new("+.extra.yandex.test", GuardDnsTargets.DirectDnsSentinel)],
            Publishers: [new("ExtraCorp", nameof(GuardAction.Direct), "extra")],
            Version: "2.0.0",
            UpdatedAt: updatedAt);
        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var signature = ecdsa.SignData(payloadBytes, HashAlgorithmName.SHA256);

        var validEnvelope = JsonSerializer.Serialize(new SignedGuardManifestEnvelope(
            "2.0.0",
            updatedAt,
            Convert.ToBase64String(payloadBytes),
            Convert.ToBase64String(signature)));

        var tmpCache = Path.Combine(Path.GetTempPath(), $"v2flux-guard-test-{Guid.NewGuid():N}.json");
        try
        {
            var registry = new GuardRegistry(registerBuiltIn: true);
            var service = new GuardManifestService(
                registry,
                tmpCache,
                "https://invalid.example/manifest.json",
                verifier,
                (_, _) => Task.FromResult(validEnvelope));
            registry.Register(service);

            var ok = await service.RefreshAsync();
            await Assert.That(ok).IsTrue();
            await Assert.That(registry.GetSnapshot().Version).IsEqualTo("2.0.0");
            await Assert.That(registry.GetSnapshot().Rules.Any(r => r.Pattern == "extra.yandex.test")).IsTrue();

            // Tamper signature -> must reject and preserve previously applied rules.
            var tamperedEnvelope = JsonSerializer.Serialize(new SignedGuardManifestEnvelope(
                "9.9.9",
                DateTimeOffset.UtcNow,
                Convert.ToBase64String(payloadBytes),
                Convert.ToBase64String(signature.Select(b => (byte)(b ^ 0xFF)).ToArray())));

            var badService = new GuardManifestService(
                registry,
                tmpCache,
                "https://invalid.example/manifest.json",
                verifier,
                (_, _) => Task.FromResult(tamperedEnvelope));

            var rejected = await badService.RefreshAsync();
            await Assert.That(rejected).IsFalse();
            await Assert.That(badService.GetStatus().LastError).IsNotNull();
            await Assert.That(registry.GetSnapshot().Version).IsEqualTo("2.0.0");
        }
        finally
        {
            if (File.Exists(tmpCache)) File.Delete(tmpCache);
        }
    }

    [Test]
    public async Task SignatureGuardCachesByFileMetadataAndRecordsDetections()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"v2flux-sig-test-{Guid.NewGuid():N}.exe");
        await File.WriteAllTextAsync(tmpFile, "dummy");
        try
        {
            var calls = 0;
            var inspector = new StubInspector(_ =>
            {
                calls++;
                return "CN=Yandex LLC, O=Yandex";
            });
            var registry = new GuardRegistry(registerBuiltIn: true);
            var hitLog = new GuardHitLog(capacity: 10);
            var guard = new ProcessSignatureGuardService(registry, hitLog, inspector);
            registry.Register(guard);

            var added1 = guard.InspectPaths([tmpFile]);
            var added2 = guard.InspectPaths([tmpFile]);

            await Assert.That(added1).IsEqualTo(1);
            await Assert.That(added2).IsEqualTo(0);
            await Assert.That(calls).IsEqualTo(1);
            await Assert.That(guard.CacheCount).IsEqualTo(1);
            await Assert.That(guard.DetectedPathsCount).IsEqualTo(1);
            await Assert.That(hitLog.GetRecent().Count).IsEqualTo(1);
            await Assert.That(registry.GetSnapshot().Rules.Any(r =>
                r.Kind == GuardMatchKind.ProcessPathExact &&
                r.Pattern == tmpFile.Replace('\\', '/'))).IsTrue();

            guard.SetEnabled(false);
            await Assert.That(registry.GetSnapshot().Rules.Any(r => r.Kind == GuardMatchKind.ProcessPathExact)).IsFalse();
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Test]
    public async Task ServiceMenuUnlockTrackerRequiresTenClicksWithinThirtySeconds()
    {
        var tracker = new ServiceMenuUnlockTracker();
        var t0 = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero);

        for (var i = 0; i < 9; i++)
        {
            await Assert.That(tracker.RegisterClick(t0.AddSeconds(i * 2))).IsFalse();
        }
        // 10th click at +18s (within 30s window) -> unlocks and resets.
        await Assert.That(tracker.RegisterClick(t0.AddSeconds(18))).IsTrue();

        // After reset, 1 click does not unlock.
        await Assert.That(tracker.RegisterClick(t0.AddSeconds(19))).IsFalse();

        // 10 clicks spread over > 30s do not unlock.
        tracker.Reset();
        var unlocked = false;
        for (var i = 0; i < 10; i++)
        {
            unlocked = tracker.RegisterClick(t0.AddSeconds(i * 4));
        }
        await Assert.That(unlocked).IsFalse();
    }

    [Test]
    public async Task ManifestRejectsUnsignedEnvelopeSpoofingRollbackAndSkipsDownloadWhenUnconfigured()
    {
        // Unconfigured verifier must NOT invoke downloader.
        var downloadCalls = 0;
        var emptyVerifier = new EcdsaManifestSignatureVerifier(new Dictionary<string, string>());
        var unconfiguredService = new GuardManifestService(
            new GuardRegistry(registerBuiltIn: true),
            Path.Combine(Path.GetTempPath(), $"v2flux-unconf-{Guid.NewGuid():N}.json"),
            "https://invalid.example/manifest.json",
            emptyVerifier,
            (_, _) =>
            {
                downloadCalls++;
                return Task.FromResult("{}");
            });
        await Assert.That(await unconfiguredService.RefreshAsync()).IsFalse();
        await Assert.That(downloadCalls).IsEqualTo(0);

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = new EcdsaManifestSignatureVerifier(Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
        var tNew = new DateTimeOffset(2026, 12, 31, 4, 0, 0, TimeSpan.Zero);
        var tOld = tNew.AddHours(-1);

        string SignEnvelope(GuardManifestPayload payload, string envVersion, DateTimeOffset envUpdatedAt)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            var sig = ecdsa.SignData(bytes, HashAlgorithmName.SHA256);
            return JsonSerializer.Serialize(new SignedGuardManifestEnvelope(
                envVersion, envUpdatedAt, Convert.ToBase64String(bytes), Convert.ToBase64String(sig)));
        }

        var tmpCache = Path.Combine(Path.GetTempPath(), $"v2flux-guard-rb-{Guid.NewGuid():N}.json");
        try
        {
            var registry = new GuardRegistry(registerBuiltIn: true);
            var currentJson = string.Empty;
            var service = new GuardManifestService(registry, tmpCache, "https://invalid.example/manifest.json", verifier, (_, _) => Task.FromResult(currentJson));
            registry.Register(service);

            // Missing signed metadata in payload -> rejected.
            currentJson = SignEnvelope(new GuardManifestPayload(Rules: []), "2.0.0", tNew);
            await Assert.That(await service.RefreshAsync()).IsFalse();

            // Envelope version spoofing -> rejected.
            currentJson = SignEnvelope(new GuardManifestPayload(Rules: [], Version: "2.0.0", UpdatedAt: tNew), "9.9.9", tNew);
            await Assert.That(await service.RefreshAsync()).IsFalse();

            // Valid v2.0.0 -> accepted.
            currentJson = SignEnvelope(new GuardManifestPayload(Rules: [], Version: "2.0.0", UpdatedAt: tNew), "2.0.0", tNew);
            await Assert.That(await service.RefreshAsync()).IsTrue();

            // Rollback to older timestamp -> rejected.
            currentJson = SignEnvelope(new GuardManifestPayload(Rules: [], Version: "2.0.1", UpdatedAt: tOld), "2.0.1", tOld);
            await Assert.That(await service.RefreshAsync()).IsFalse();

            // Rollback to lower version -> rejected.
            currentJson = SignEnvelope(new GuardManifestPayload(Rules: [], Version: "1.9.0", UpdatedAt: tNew.AddMinutes(5)), "1.9.0", tNew.AddMinutes(5));
            await Assert.That(await service.RefreshAsync()).IsFalse();
        }
        finally
        {
            if (File.Exists(tmpCache)) File.Delete(tmpCache);
        }
    }

    [Test]
    public async Task SignatureGuardSkipsPathsWithCommasSoMihomoConfigStaysValid()
    {
        var tmpFile = Path.Combine(Path.GetTempPath(), $"v2flux-sig,comma-{Guid.NewGuid():N}.exe");
        await File.WriteAllTextAsync(tmpFile, "dummy");
        try
        {
            var inspector = new StubInspector(_ => "CN=Yandex LLC, O=Yandex");
            var registry = new GuardRegistry(registerBuiltIn: true);
            var guard = new ProcessSignatureGuardService(registry, new GuardHitLog(), inspector);
            registry.Register(guard);

            var added = guard.InspectPaths([tmpFile]);
            await Assert.That(added).IsEqualTo(0);

            var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
                Plan(), EmptyRules(), Mode: MihomoMode.Rule, Tun: new TunSettings(), Guard: registry.GetSnapshot()));
            await Assert.That(yaml).DoesNotContain(tmpFile);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }

    [Test]
    public async Task GuardRegexRulesWithCommasAreRejectedInManifestAndGenerator()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var verifier = new EcdsaManifestSignatureVerifier(Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
        var updatedAt = new DateTimeOffset(2026, 12, 31, 5, 0, 0, TimeSpan.Zero);
        var payload = new GuardManifestPayload(
            Rules:
            [
                new GuardManifestRuleDto("m:comma-regex", "test", "ProcessNameRegex", "^foo{1,3}$", "Direct", "invalid comma quantifier"),
                new GuardManifestRuleDto("m:valid-regex", "test", "ProcessNameRegex", "^bar+$", "Direct", "valid regex")
            ],
            Version: "2.0.0",
            UpdatedAt: updatedAt);
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        var sig = ecdsa.SignData(bytes, HashAlgorithmName.SHA256);
        var envelope = JsonSerializer.Serialize(new SignedGuardManifestEnvelope(
            "2.0.0", updatedAt, Convert.ToBase64String(bytes), Convert.ToBase64String(sig)));

        var tmpCache = Path.Combine(Path.GetTempPath(), $"v2flux-manifest-comma-{Guid.NewGuid():N}.json");
        try
        {
            var registry = new GuardRegistry(registerBuiltIn: false);
            var manifest = new GuardManifestService(
                registry,
                tmpCache,
                "https://example.invalid/manifest.json",
                verifier,
                (_, _) => Task.FromResult(envelope));
            registry.Register(manifest);

            var ok = await manifest.RefreshAsync();
            await Assert.That(ok).IsTrue();
            var ids = registry.GetSnapshot().Rules.Select(r => r.Id).ToList();
            await Assert.That(ids).DoesNotContain("m:comma-regex");
            await Assert.That(ids).Contains("m:valid-regex");

            // Even if a provider directly supplies a regex rule with a comma, MihomoConfigGenerator must drop it.
            var directRegistry = new GuardRegistry(registerBuiltIn: false);
            directRegistry.Register(new StubProvider("direct", 10, new GuardProviderContribution(
                [new GuardRuleEntry("d:comma", "test", GuardMatchKind.ProcessPathRegex, @"^C:\\a{1,2}\\app\.exe$", GuardAction.Direct, "bad")],
                [], [])));
            var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
                Plan(), EmptyRules(), Mode: MihomoMode.Rule, Tun: new TunSettings(), Guard: directRegistry.GetSnapshot()));
            await Assert.That(yaml).DoesNotContain("a{1,2}");
        }
        finally
        {
            if (File.Exists(tmpCache)) File.Delete(tmpCache);
        }
    }

    private sealed class StubProvider(string name, int priority, GuardProviderContribution contribution) : IGuardRuleProvider
    {
        public string Name => name;
        public int Priority => priority;
        public GuardProviderContribution GetContribution() => contribution;
    }

    private sealed class StubInspector(Func<string, string?> lookup) : IProcessSignatureInspector
    {
        public string? GetPublisherSubject(string filePath) => lookup(filePath);
    }
}
