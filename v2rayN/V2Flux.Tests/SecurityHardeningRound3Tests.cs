using System.Net.Sockets;
using System.Reflection;
using System.Text.RegularExpressions;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

public class SecurityHardeningRound3Tests
{
    [Test]
    public async Task LinuxSecretServiceIgnoresPathAndUsesOnlyTrustedDirectories()
    {
        if (!OperatingSystem.IsLinux()) return;

        var tempDir = Path.Combine(Path.GetTempPath(), $"v2fl-st-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var fakeTool = Path.Combine(tempDir, "secret-tool");
        File.WriteAllText(fakeTool, "#!/bin/sh\necho pwned\n");
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", $"{tempDir}:{oldPath}");
            var found = LinuxSecretServiceProtector.FindSecretTool();
            await Assert.That(found).IsNotEqualTo(fakeTool);
            if (found is not null)
            {
                await Assert.That(found is "/usr/bin/secret-tool" or "/bin/secret-tool").IsTrue();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", oldPath);
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task LinuxBrokerClientRejectsNonRootSocketListener()
    {
        if (!OperatingSystem.IsLinux() || LinuxAppBoundBrokerServer.GetEffectiveUid() == 0)
        {
            // When running as root (uid 0) inside a container, verify SO_PEERCRED reads uid 0 directly.
            if (OperatingSystem.IsLinux())
            {
                var sockPath = Path.Combine(Path.GetTempPath(), $"v2fl-cred-{Guid.NewGuid():N}.sock");
                using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    server.Bind(new UnixDomainSocketEndPoint(sockPath));
                    server.Listen(1);
                    using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    var acceptTask = server.AcceptAsync();
                    client.Connect(new UnixDomainSocketEndPoint(sockPath));
                    using var accepted = await acceptTask;
                    var ok = LinuxAppBoundBrokerServer.TryGetPeerCredentials(client, out var pid, out var uid);
                    await Assert.That(ok).IsTrue();
                    await Assert.That(pid).IsGreaterThan(0);
                    await Assert.That(uid).IsEqualTo(LinuxAppBoundBrokerServer.GetEffectiveUid());
                }
                finally
                {
                    try { File.Delete(sockPath); } catch { }
                }
            }
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), $"v2fl-br-{Guid.NewGuid():N}.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            listener.Listen(1);
            var client = new LinuxAppBoundBrokerClient(path);
            await Assert.That(client.IsAvailable).IsFalse();
            await Assert.That(() =>
            {
                if (OperatingSystem.IsLinux()) client.Protect(new byte[32]);
            }).Throws<System.Security.Cryptography.CryptographicException>();
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Test]
    public async Task FileAclHelperCreatesOwnerOnlyFilesAndDirectories()
    {
        if (OperatingSystem.IsWindows()) return;

        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-acl-{Guid.NewGuid():N}");
        var file = Path.Combine(dir, "secret.bin");
        try
        {
            FileAclHelper.WriteAllBytesOwnerOnly(file, [1, 2, 3, 4]);
            await Assert.That(File.GetUnixFileMode(dir))
                .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            await Assert.That(File.GetUnixFileMode(file))
                .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task SqlCipherMigratorRejectsMalformedOrInjectableKeys()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"v2fl-sql-{Guid.NewGuid():N}.db");
        try
        {
            File.WriteAllText(dbPath, "not-a-db");
            foreach (var bad in new[]
            {
                "",
                "plain-passphrase",
                "x'deadbeef'",
                $"x'{new string('a', 64)}'; DROP TABLE x; --",
                $"x'{new string('g', 64)}'",
            })
            {
                await Assert.That(() => SqlCipherMigrator.EnsureEncrypted(dbPath, bad))
                    .Throws<ArgumentException>();
            }

            // Valid 64-hex key passes validation and returns false for non-SQLite input.
            var validKey = $"x'{new string('a', 64)}'";
            await Assert.That(SqlCipherMigrator.EnsureEncrypted(dbPath, validKey)).IsFalse();
        }
        finally
        {
            try { File.Delete(dbPath); } catch { }
        }
    }

    [Test]
    public async Task LogRedactorMasksCliFlagsRealityParamsRootPathAndMac()
    {
        var cliRedacted = LogRedactor.Redact("cmd --password supersecret --token tok123");
        await Assert.That(cliRedacted).DoesNotContain("supersecret");
        await Assert.That(cliRedacted).DoesNotContain("tok123");

        var realityRedacted = LogRedactor.Redact("serverName=vpn.example.com\npbk=AbCd1234\nsid=01020304");
        await Assert.That(realityRedacted).DoesNotContain("vpn.example.com");
        await Assert.That(realityRedacted).DoesNotContain("AbCd1234");
        await Assert.That(realityRedacted).DoesNotContain("01020304");

        var pathRedacted = LogRedactor.Redact("reading /root/.config/app failed");
        await Assert.That(pathRedacted).DoesNotContain("/root/.config");
        await Assert.That(pathRedacted).Contains("<user-path>");

        var macRedacted = LogRedactor.Redact("iface AA:BB:CC:DD:EE:FF alt aa-bb-cc-dd-ee-ff");
        await Assert.That(macRedacted).DoesNotContain("AA:BB:CC:DD:EE:FF");
        await Assert.That(macRedacted).DoesNotContain("aa-bb-cc-dd-ee-ff");
        await Assert.That(macRedacted).Contains("<mac>");
    }

    [Test]
    public async Task ClashApiManagerRegexesHaveMatchTimeoutsConfigured()
    {
        var fields = typeof(ClashApiManager)
            .GetFields(BindingFlags.Static | BindingFlags.NonPublic)
            .Where(f => f.FieldType == typeof(Regex))
            .ToList();

        await Assert.That(fields.Count).IsGreaterThanOrEqualTo(4);
        foreach (var field in fields)
        {
            var regex = (Regex)field.GetValue(null)!;
            await Assert.That(regex.MatchTimeout).IsNotEqualTo(Regex.InfiniteMatchTimeout);
        }

        var sanitized = ClashApiManager.SanitizeControllerError("password=mysecret bearer 1234567890abcdef");
        await Assert.That(sanitized).DoesNotContain("mysecret");
        await Assert.That(sanitized).DoesNotContain("1234567890abcdef");
    }
}
