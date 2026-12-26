using NLog;
using NLog.Config;
using NLog.Targets;
using ServiceLib.Common;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

[NotInParallel]
public class GuiLogTests
{
    [Test]
    public async Task RetentionRemovesOldArchivesButPreservesActiveLogAndUnrelatedReport()
    {
        var dir = Path.Combine(Path.GetTempPath(), "v2flux-log-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var active = "2026-12-20.txt";
            var oldest = "2026-12-18.01.txt";
            var old = "2026-12-19.txt";
            var recent = "2026-12-20.01.txt";
            var report = "report.txt";
            var time = new DateTime(2026, 12, 20, 1, 0, 0, DateTimeKind.Utc);
            void Write(string name, int size, int offset)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllBytes(path, new byte[size]);
                File.SetLastWriteTimeUtc(path, time.AddMinutes(offset));
            }
            Write(active, 10, -5);
            Write(oldest, 10, -3);
            Write(old, 10, -2);
            Write(recent, 10, -1);
            Write(report, 30, -10);

            GuiLogRetention.Trim(dir, 20, active);

            await Assert.That(File.Exists(Path.Combine(dir, active))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, recent))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, oldest))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, old))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, report))).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task RetentionHandlesTimestampedSessionLogsAndLegacyDailyLogs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "v2flux-log-retention-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var active = "2026-12-22_21-50-00.txt";
            var oldDaily = "2026-12-19.txt";
            var oldDailyArchive = "2026-12-18.01.txt";
            var oldSession = "2026-12-21_10-00-00.txt";
            var recentSessionArchive = "2026-12-22_21-50-00.01.txt";
            var report = "report.txt";
            var time = new DateTime(2026, 12, 22, 18, 50, 0, DateTimeKind.Utc);
            void Write(string name, int size, int offset)
            {
                var path = Path.Combine(dir, name);
                File.WriteAllBytes(path, new byte[size]);
                File.SetLastWriteTimeUtc(path, time.AddMinutes(offset));
            }
            Write(active, 10, -5);
            Write(oldDailyArchive, 10, -4);
            Write(oldDaily, 10, -3);
            Write(oldSession, 10, -2);
            Write(recentSessionArchive, 10, -1);
            Write(report, 30, -10);

            GuiLogRetention.Trim(dir, 20, active);

            await Assert.That(File.Exists(Path.Combine(dir, active))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, recentSessionArchive))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(dir, oldDailyArchive))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, oldDaily))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, oldSession))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, report))).IsTrue();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public async Task LoggingBoundaryRedactsMessagesAndNestedExceptions()
    {
        var previous = LogManager.Configuration;
        var wasEnabled = LogManager.IsLoggingEnabled();
        var target = new MemoryTarget { Layout = "${message}" };
        var configuration = new LoggingConfiguration();
        configuration.AddRule(LogLevel.Debug, LogLevel.Fatal, target);
        LogManager.Configuration = configuration;
        Logging.LoggingEnabled(true);
        try
        {
            Logging.SaveLog("Request https://subscription.example/canary-url#private name");
            Logging.SaveLog("Password=canary-password");
            Logging.SaveLog("remote endpoint 203.0.113.7:443 and 2001:db8::7; server.example");
            Logging.SaveLog("user 46f7ee71-30e2-47eb-94f2-f127e1b7c2ce");
            Logging.SaveLog("failure", new InvalidOperationException("secret=canary-exception",
                new IOException("Authorization: Bearer canary-inner-token")));
            Logging.SaveLog("{\"outbounds\":[{\"unlabelled\":\"canary-raw-config\"}]}");
            LogManager.Flush();
            var output = string.Join('\n', target.Logs);
            foreach (var literal in new[] { "canary-url", "private name", "canary-password", "203.0.113.7", "2001:db8::7", "server.example", "46f7ee71-30e2-47eb-94f2-f127e1b7c2ce", "canary-exception", "canary-inner-token", "canary-raw-config" })
                await Assert.That(output).DoesNotContain(literal);
            await Assert.That(output).Contains("InvalidOperationException");
            await Assert.That(output).Contains("IOException");
            await Assert.That(output).Contains("<configuration redacted>");
        }
        finally
        {
            LogManager.Configuration = previous;
            Logging.LoggingEnabled(wasEnabled);
        }
    }

    [Test]
    public async Task LogRedactorPreservesVersionsAndMultilineCrashContextWhileRedactingSecrets()
    {
        var versionText = LogRedactor.Redact("v2Flux 0.1.4 | Core (v2RayN) 8.0.6");
        await Assert.That(versionText).Contains("0.1.4");
        await Assert.That(versionText).Contains("8.0.6");

        var ipsText = LogRedactor.Redact("a=203.0.113.7 b=203.0.113.7:443 c=2001:db8::7 d=[2001:db8::7]:443");
        await Assert.That(ipsText).DoesNotContain("203.0.113.7");
        await Assert.That(ipsText).DoesNotContain("2001:db8::7");
        await Assert.That(ipsText).Contains("<ip>");

        var crash =
            "CoreHandler: Xray exited during startup (pid=1234, exitCode=23); recent output:\n" +
            "{\"outbounds\":[{\"protocol\":\"vless\",\"secret\":\"canary-val\"}]}\n" +
            "Failed to start: app/proxyman/outbound: failed to build outbound";
        var redacted = LogRedactor.Redact(crash);
        await Assert.That(redacted).Contains("exitCode=23");
        await Assert.That(redacted).Contains("<configuration redacted>");
        await Assert.That(redacted).DoesNotContain("canary-val");
        await Assert.That(redacted).Contains("failed to build outbound");
    }

    [Test]
    public async Task ValidatorOutputCaptureBoundsLinesAndDrainsStream()
    {
        var content = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"line-{i}"));
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
        using var reader = new StreamReader(stream);

        var captured = await ServiceLib.V2Flux.Runtime.CoreConfigValidator.ReadBoundedLinesAsync(
            reader, maxLines: 25, maxChars: 4096, CancellationToken.None);

        await Assert.That(captured.Count).IsEqualTo(25);
        await Assert.That(captured[0]).IsEqualTo("line-1");
        await Assert.That(captured[24]).IsEqualTo("line-25");
        await Assert.That(reader.EndOfStream).IsTrue();
    }
}
