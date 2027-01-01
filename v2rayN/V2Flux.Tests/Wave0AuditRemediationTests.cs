using System.Net;
using System.Security.Cryptography;
using ServiceLib.Common;
using ServiceLib.V2Flux.Runtime;
using ServiceLib.V2Flux.Security;
using V2Flux.Integration;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

public class Wave0AuditRemediationTests
{
    [Test]
    public async Task SelectMacOsTunInterfacePrefersNewUtunInMihomoRangeAndIgnoresExisting()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "utun0", "utun1" };
        var candidates = new (string Name, IReadOnlyList<IPAddress> Addresses)[]
        {
            ("utun0", [IPAddress.Parse("10.0.0.2")]),
            ("utun1", [IPAddress.Parse("fe80::1")]),
            ("utun2", [IPAddress.Parse("172.16.0.5")]),
            ("utun3", [IPAddress.Parse("198.18.0.1")]),
            ("lo0", [IPAddress.Parse("198.18.0.2")]),
            ("utunX", [IPAddress.Parse("198.18.0.3")]),
        };

        var detected = TunInterfaceProbe.SelectMacOsTunInterface(candidates, existing);
        await Assert.That(detected).IsEqualTo("utun3");
    }

    [Test]
    public async Task SelectMacOsTunInterfaceAcceptsReusedUtunWithMihomoRangeAndSkipsUnusableIps()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "utun4" };
        var reused = TunInterfaceProbe.SelectMacOsTunInterface(
            [("utun4", [IPAddress.Parse("198.18.0.1")])], existing);
        await Assert.That(reused).IsEqualTo("utun4");

        var unusable = TunInterfaceProbe.SelectMacOsTunInterface(
            [("utun5", [IPAddress.Parse("169.254.1.2"), IPAddress.Parse("fe80::1")])], existing);
        await Assert.That(unusable).IsNull();
    }

    [Test]
    public async Task BuildPfRulesAllowsOnlySpecificValidUtunInterface()
    {
        var withUtun = KillSwitchRuleBuilder.BuildPfRules(new EgressGuardOptions("utun7", "/usr/bin/mihomo", true, true));
        await Assert.That(withUtun).Contains("pass out quick on utun7 all");
        await Assert.That(withUtun).DoesNotContain("pass out quick on utun0 all");
        await Assert.That(withUtun).DoesNotContain("pass out quick on utun15 all");

        var withPlaceholder = KillSwitchRuleBuilder.BuildPfRules(new EgressGuardOptions("v2flux_tun", "/usr/bin/mihomo", true, true));
        await Assert.That(withPlaceholder).DoesNotContain("pass out quick on utun");
        await Assert.That(withPlaceholder).DoesNotContain("pass out quick on v2flux_tun");
    }

    [Test]
    public async Task MacOsPfGuardEnablesDisabledPfUsesSudoFallbackFlushesStatesAndReleasesToken()
    {
        var calls = new List<(string File, string Args, string? Stdin)>();
        string? savedToken = null;
        var markerDeleted = false;
        const string secret = "hunter2-secret";
        var guard = new MacOsPfGuard(
            (file, args, stdin, _) =>
            {
                calls.Add((file, args, stdin));
                if (file == FirewallCommand.TrustedSudoPath && args == $"-n {FirewallCommand.TrustedPfctlPath} -s info")
                    return Task.FromResult(EgressGuardResult.Failure($"sudo: a password is required ({secret})"));
                if (args.Contains("-s info", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("Status: Disabled"));
                if (args.Contains(" -E", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("pf enabled\nToken : 1234567890"));
                if (args.Contains("-s rules", StringComparison.Ordinal) && args.Contains("-a ", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("pass out quick on lo0 all\npass out quick on utun4 all\nblock drop out quick all\n"));
                if (args.Contains("-s rules", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("anchor \"com.apple/*\" all\n"));
                return Task.FromResult(EgressGuardResult.Success("ok"));
            },
            () => secret,
            isPrivileged: false,
            writeMarker: token => savedToken = token,
            readMarkerPfToken: () => savedToken,
            deleteMarker: () => { markerDeleted = true; savedToken = null; });

        var arm = await guard.ArmAsync(new EgressGuardOptions("utun4", "/bin/mihomo", true, true));
        await Assert.That(arm.Ok).IsTrue();
        await Assert.That(guard.IsArmed).IsTrue();
        await Assert.That(savedToken).IsEqualTo("1234567890");
        await Assert.That(calls.Any(c => c.File == FirewallCommand.TrustedSudoPath && c.Args.StartsWith($"-k -S -p \"\" {FirewallCommand.TrustedPfctlPath} -s info", StringComparison.Ordinal) && c.Stdin == secret + "\n")).IsTrue();
        await Assert.That(calls.Any(c => c.Args.Contains("-k 0.0.0.0/0", StringComparison.Ordinal))).IsTrue();
        await Assert.That(calls.Any(c => c.Args.Contains("-k ::/0", StringComparison.Ordinal))).IsTrue();

        var disarm = await guard.DisarmAsync();
        await Assert.That(disarm.Ok).IsTrue();
        await Assert.That(guard.IsArmed).IsFalse();
        await Assert.That(markerDeleted).IsTrue();
        await Assert.That(calls.Any(c => c.Args.Contains("-X 1234567890", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task MacOsPfGuardRejectsInjectedPfToken()
    {
        var calls = new List<string>();
        var guard = new MacOsPfGuard(
            (_, args, _, _) =>
            {
                calls.Add(args);
                return Task.FromResult(EgressGuardResult.Success("ok"));
            },
            () => null,
            isPrivileged: true,
            writeMarker: _ => { },
            readMarkerPfToken: () => "12345 -f /tmp/evil.conf",
            deleteMarker: () => { });

        var disarm = await guard.DisarmAsync();
        await Assert.That(disarm.Ok).IsTrue();
        await Assert.That(calls.Any(a => a.Contains("-X", StringComparison.Ordinal))).IsFalse();
        await Assert.That(MacOsPfGuard.ParsePfToken("Token : 12345;id")).IsNull();
        await Assert.That(GuardMarker.IsValidPfToken("12345 -d")).IsFalse();
        await Assert.That(GuardMarker.IsValidPfToken("987654321")).IsTrue();
    }

    [Test]
    public async Task MacOsPfGuardRedactsPasswordAndReleasesTokenOnAnchorFailure()
    {
        var calls = new List<string>();
        const string secret = "super-secret-pw";
        var guard = new MacOsPfGuard(
            (_, args, _, _) =>
            {
                calls.Add(args);
                if (args == $"-n {FirewallCommand.TrustedPfctlPath} -s info")
                    return Task.FromResult(EgressGuardResult.Failure("sudo: a password is required"));
                if (args.Contains("-s info", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("Status: Disabled"));
                if (args.Contains(" -E", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Success("pf enabled\nToken : 998877"));
                if (args.Contains(" -f ", StringComparison.Ordinal))
                    return Task.FromResult(EgressGuardResult.Failure($"syntax error near {secret}"));
                return Task.FromResult(EgressGuardResult.Success("ok"));
            },
            () => secret,
            isPrivileged: false,
            writeMarker: _ => { },
            readMarkerPfToken: () => null,
            deleteMarker: () => { });

        var arm = await guard.ArmAsync(new EgressGuardOptions("utun2", "/bin/mihomo", true, true));
        await Assert.That(arm.Ok).IsFalse();
        await Assert.That(arm.Message).DoesNotContain(secret);
        await Assert.That(arm.Message).Contains("[REDACTED]");
        await Assert.That(calls.Any(a => a.Contains("-X 998877", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task BundleBinSyncOverwritesWhenVersionOrInputsStampChanges()
    {
        var root = Path.Combine(Path.GetTempPath(), $"v2fl-binsync-{Guid.NewGuid():N}");
        var from = Path.Combine(root, "app", "bin");
        var appRoot = Path.Combine(root, "app");
        var to = Path.Combine(root, "storage", "bin");
        Directory.CreateDirectory(from);
        Directory.CreateDirectory(to);
        try
        {
            var srcBin = Path.Combine(from, "xray");
            var dstBin = Path.Combine(to, "xray");
            await File.WriteAllTextAsync(Path.Combine(appRoot, "RELEASE_INPUTS.json"), "{\"v\":1}");
            await File.WriteAllTextAsync(srcBin, "v1");

            BundleBinSync.SyncBundleBin(from, to, appRoot, "0.1.10");
            await Assert.That(await File.ReadAllTextAsync(dstBin)).IsEqualTo("v1");

            // Same stamp must not overwrite an existing file.
            await File.WriteAllTextAsync(srcBin, "v1-modified");
            BundleBinSync.SyncBundleBin(from, to, appRoot, "0.1.10");
            await Assert.That(await File.ReadAllTextAsync(dstBin)).IsEqualTo("v1");

            // Changed version stamp must overwrite.
            BundleBinSync.SyncBundleBin(from, to, appRoot, "0.1.11");
            await Assert.That(await File.ReadAllTextAsync(dstBin)).IsEqualTo("v1-modified");

            // Changed RELEASE_INPUTS.json stamp must overwrite even at the same app version.
            await File.WriteAllTextAsync(Path.Combine(appRoot, "RELEASE_INPUTS.json"), "{\"v\":2}");
            await File.WriteAllTextAsync(srcBin, "v2-inputs");
            BundleBinSync.SyncBundleBin(from, to, appRoot, "0.1.11");
            await Assert.That(await File.ReadAllTextAsync(dstBin)).IsEqualTo("v2-inputs");

            // Without RELEASE_INPUTS.json, changing a binary size/mtime must still update the stamp and overwrite.
            File.Delete(Path.Combine(appRoot, "RELEASE_INPUTS.json"));
            await File.WriteAllTextAsync(srcBin, "v3-no-inputs-longer");
            BundleBinSync.SyncBundleBin(from, to, appRoot, "0.1.11");
            await Assert.That(await File.ReadAllTextAsync(dstBin)).IsEqualTo("v3-no-inputs-longer");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task IsPackagedInstallPathDetectsMacOsAppBundleOnly()
    {
        await Assert.That(Utils.IsPackagedInstallPath("/Applications/v2Flux.app/Contents/MacOS", isWindows: false, isMacOs: true)).IsTrue();
        await Assert.That(Utils.IsPackagedInstallPath("/Users/test/Downloads/v2Flux-macos-arm64", isWindows: false, isMacOs: true)).IsFalse();
        await Assert.That(Utils.IsPackagedInstallPath("/Applications/v2Flux.app/Contents/MacOS", isWindows: true, isMacOs: false)).IsFalse();
        await Assert.That(Utils.IsPackagedInstallPath("/opt/v2rayN", isWindows: false, isMacOs: false)).IsTrue();
    }

    [Test]
    public async Task MacOsAppBindingEntropyIsStableAcrossAppTranslocationAndMove()
    {
        var translocated = "/private/var/folders/ab/cd/T/AppTranslocation/11111111-2222-3333-4444-555555555555/d/v2Flux.app/Contents/MacOS/v2Flux";
        var installed = "/Applications/v2Flux.app/Contents/MacOS/v2Flux";

        await Assert.That(SecurityProtocol.IsMacOsAppTranslocated(translocated)).IsTrue();
        await Assert.That(SecurityProtocol.IsMacOsAppTranslocated(installed)).IsFalse();

        var aadBefore = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.MacOsKeychain.v1", isMacOs: true, executablePath: translocated);
        var aadAfter = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.MacOsKeychain.v1", isMacOs: true, executablePath: installed);
        await Assert.That(aadBefore.SequenceEqual(aadAfter)).IsTrue();

        var linuxA = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.Linux.v1", isMacOs: false, executablePath: "/opt/a/v2Flux");
        var linuxB = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.Linux.v1", isMacOs: false, executablePath: "/opt/b/v2Flux");
        await Assert.That(linuxA.SequenceEqual(linuxB)).IsFalse();
    }

    [Test]
    public async Task PfEnableCapturesTokenOnStandardErrorAlongsideOutput()
    {
        if (OperatingSystem.IsWindows()) return;
        var result = await FirewallCommand.RunAsync("/bin/sh",
            "-c \"echo enabled && echo Token : 12345 >&2\"", includeStderrOnSuccess: true);
        await Assert.That(result.Ok).IsTrue();
        await Assert.That(MacOsPfGuard.ParsePfToken(result.Message)).IsEqualTo("12345");
    }

    [Test]
    public async Task ConfigSecretMaskerMasksIpWithPortAndExtendedYamlSecrets()
    {
        var json = """{"note":"connect 198.51.100.7:8443 dns=tls://8.8.8.8:853 v6=[2001:db8::1]:443 local=127.0.0.1:10808"}""";
        var masked = ConfigSecretMasker.MaskJsonForArchive(json);
        await Assert.That(masked).DoesNotContain("198.51.100.7");
        await Assert.That(masked).DoesNotContain("8.8.8.8");
        await Assert.That(masked).DoesNotContain("2001:db8::1");
        await Assert.That(masked).Contains("127.0.0.1:10808");

        var yaml = """
            pre-shared-key: psk-1
            presharedkey: psk-2
            privatekey: priv-1
            publickey: pub-1
            secretkey: sec-1
            pass: my-pass
            user: my-user
            shortid: abcd1234
            auth-str: my-auth
            obfs-password: my-obfs
            token: my-token
            """;
        var maskedYaml = ConfigSecretMasker.MaskYaml(yaml, maskNetworkIdentifiers: false);
        foreach (var leaked in new[] { "psk-1", "psk-2", "priv-1", "pub-1", "sec-1", "my-pass", "my-user", "abcd1234", "my-auth", "my-obfs", "my-token" })
        {
            await Assert.That(maskedYaml).DoesNotContain(leaked);
        }
    }

    [Test]
    public async Task CorruptBrokerKeyAndMachineSaltFailClosedWithoutOverwriting()
    {
        var root = Path.Combine(Path.GetTempPath(), $"v2fl-sec2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var saltPath = Path.Combine(root, "machine.salt");
            var brokerPath = Path.Combine(root, "broker.key");
            var corrupt = new byte[] { 1, 2, 3, 4, 5 };
            await File.WriteAllBytesAsync(saltPath, corrupt);
            await File.WriteAllBytesAsync(brokerPath, corrupt);

            await Assert.That(() => ExternalMachineSalt.LoadOrCreate(saltPath, createIfMissing: true))
                .Throws<CryptographicException>();
            await Assert.That((await File.ReadAllBytesAsync(saltPath)).SequenceEqual(corrupt)).IsTrue();

            if (OperatingSystem.IsLinux())
            {
#pragma warning disable CA1416
                await Assert.That(() => LinuxAppBoundBrokerServer.LoadOrCreateBrokerKey(brokerPath))
                    .Throws<CryptographicException>();
#pragma warning restore CA1416
                await Assert.That((await File.ReadAllBytesAsync(brokerPath)).SequenceEqual(corrupt)).IsTrue();
            }

            // Fresh creation succeeds atomically with 32 bytes and leaves no .tmp files.
            var freshSaltPath = Path.Combine(root, "fresh.salt");
            var freshSalt = ExternalMachineSalt.LoadOrCreate(freshSaltPath, createIfMissing: true);
            await Assert.That(freshSalt.Length).IsEqualTo(32);
            await Assert.That(Directory.GetFiles(root, "*.tmp").Length).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
