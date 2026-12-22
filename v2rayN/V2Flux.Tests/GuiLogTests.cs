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
}
