using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Entities;
using ServiceLib.Services;
using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class RuntimeNoSecretFilesTests
{
    [Test]
    [NotInParallel("RuntimeConfigFiles")]
    public async Task CandidateForXrayUsesInMemoryConfigAndDeletesStaleConfigJson()
    {
        var mainFile = Utils.GetBinConfigPath(Global.CoreConfigFileName);
        await File.WriteAllTextAsync(mainFile, """{"stale":"secret"}""");

        var mainCtx = new CoreConfigContext
        {
            RunCoreType = ECoreType.Xray,
            IsTunEnabled = false,
            Node = new ProfileItem { ConfigType = EConfigType.VLESS, Address = "example.com", Port = 443 },
            AppConfig = new Config(),
        };

        using var candidate = new CoreConfigCandidate(mainCtx, pre: null);
        await Assert.That(candidate.UseInMemoryMainConfig).IsTrue();
        candidate.Backup();
        candidate.Install();
        await Assert.That(File.Exists(mainFile)).IsFalse();
    }

    [Test]
    public async Task ProcessServiceStreamsUtf8WithoutBomAndClosesStdin()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/bin/cat"))
        {
            return;
        }

        const string payload = """{"log":{"loglevel":"warning"},"secret":"stdin-only-token"}""";
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var proc = new ProcessService(
            fileName: "/bin/cat",
            arguments: string.Empty,
            workingDirectory: Path.GetTempPath(),
            displayLog: true,
            redirectInput: true,
            environmentVars: null,
            updateFunc: (_, msg) =>
            {
                if (msg.Contains("stdin-only-token", StringComparison.Ordinal)) received.TrySetResult();
                return Task.CompletedTask;
            });

        await proc.StartAsync(payload, closeStdinAfterWrite: true);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (!proc.HasExited && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }
        await Assert.That(proc.HasExited).IsTrue();
        // The process handle may signal exit before the final stdout callback.
        await received.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var recent = proc.GetRecentOutput();
        await Assert.That(recent.Contains("stdin-only-token", StringComparison.Ordinal)).IsTrue();
        await Assert.That(recent.Contains('\uFEFF')).IsFalse();
    }
}
