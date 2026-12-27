using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class ConfigRollbackTests
{
    [Test]
    public async Task RepeatedFailedFinishPreservesRestoredConfig()
    {
        using var files = new ConfigFiles();
        File.WriteAllText(files.Target, "old-config");
        var rollback = new ConfigRollback(files.Target);
        rollback.InstallCandidate(files.CreateCandidate());

        rollback.Finish(started: false);
        rollback.Finish(started: false);

        await Assert.That(File.ReadAllText(files.Target)).IsEqualTo("old-config");
        await Assert.That(files.BackupCount).IsEqualTo(0);
    }

    [Test]
    public async Task SuccessfulFinishKeepsCandidateAndDiscardsBackup()
    {
        using var files = new ConfigFiles();
        File.WriteAllText(files.Target, "old-config");
        var rollback = new ConfigRollback(files.Target);
        rollback.InstallCandidate(files.CreateCandidate());

        rollback.Finish(started: true);
        rollback.Finish(started: false);

        await Assert.That(File.ReadAllText(files.Target)).IsEqualTo("new-config");
        await Assert.That(files.BackupCount).IsEqualTo(0);
    }

    [Test]
    public async Task FailedFinishRemovesTargetWhenNoOriginalExists()
    {
        using var files = new ConfigFiles();
        var rollback = new ConfigRollback(files.Target);
        rollback.InstallCandidate(files.CreateCandidate());

        await Assert.That(rollback.Restore()).IsTrue();
        await Assert.That(File.Exists(files.Target)).IsFalse();
        rollback.Finish(started: false);
        rollback.Finish(started: false);

        await Assert.That(File.Exists(files.Target)).IsFalse();
        await Assert.That(files.BackupCount).IsEqualTo(0);
    }

    [Test]
    public async Task RestoreReturnsTrueAndRestoresOriginalWhenOriginalExisted()
    {
        using var files = new ConfigFiles();
        File.WriteAllText(files.Target, "old-config");
        var rollback = new ConfigRollback(files.Target);
        rollback.InstallCandidate(files.CreateCandidate());

        await Assert.That(rollback.Restore()).IsTrue();
        await Assert.That(File.ReadAllText(files.Target)).IsEqualTo("old-config");
        await Assert.That(files.BackupCount).IsEqualTo(0);

        rollback.Finish(started: false);
        await Assert.That(File.ReadAllText(files.Target)).IsEqualTo("old-config");
    }

    [Test]
    public async Task RestoreReturnsFalseWhenTargetCannotBeRemoved()
    {
        using var files = new ConfigFiles();
        var rollback = new ConfigRollback(files.Target);
        rollback.InstallCandidate(files.CreateCandidate());

        // Replace target with a directory so File.Delete fails deterministically even under root.
        File.Delete(files.Target);
        Directory.CreateDirectory(files.Target);
        try
        {
            await Assert.That(rollback.Restore()).IsFalse();
        }
        finally
        {
            Directory.Delete(files.Target, recursive: true);
        }
    }

    [Test]
    public async Task MihomoConfigSwitchRestoresPreviousYamlOnFailure()
    {
        var calls = new List<string>();
        var rules = new MihomoConfigSwitch("old-yaml-with-hot-rules", yaml =>
        {
            calls.Add(yaml);
            return Task.FromResult(new ServiceLib.Models.Dto.RetResult(true, "ok", null));
        });

        await Assert.That((await rules.ApplyAsync("new-yaml-B")).Success).IsTrue();
        await Assert.That(await rules.RestoreAsync()).IsTrue();

        await Assert.That(calls).Count().IsEqualTo(2);
        await Assert.That(calls[0]).IsEqualTo("new-yaml-B");
        await Assert.That(calls[1]).IsEqualTo("old-yaml-with-hot-rules");
    }

    [Test]
    public async Task MihomoConfigSwitchReportsFailureWhenRestoreFails()
    {
        var attempt = 0;
        var rules = new MihomoConfigSwitch("old-yaml-A", _ =>
        {
            attempt++;
            return Task.FromResult(new ServiceLib.Models.Dto.RetResult(attempt == 1, attempt == 1 ? "ok" : "rejected", null));
        });

        await Assert.That((await rules.ApplyAsync("new-yaml-B")).Success).IsTrue();
        await Assert.That(await rules.RestoreAsync()).IsFalse();
    }

    [Test]
    public async Task RollbackReplacesReadOnlyTarget()
    {
        using var files = new ConfigFiles();
        File.WriteAllText(files.Target, "old-config");
        File.SetAttributes(files.Target, File.GetAttributes(files.Target) | FileAttributes.ReadOnly);
        var rollback = new ConfigRollback(files.Target);

        rollback.InstallCandidate(files.CreateCandidate());
        rollback.Finish(started: false);

        await Assert.That(File.ReadAllText(files.Target)).IsEqualTo("old-config");
    }

    [Test]
    public async Task ConfigAndBackupHaveOwnerOnlyPermissionsOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;

        using var files = new ConfigFiles();
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.WriteAllText(files.Target, "old-config");
        File.SetUnixFileMode(files.Target, ownerOnly | UnixFileMode.GroupRead);
        var rollback = new ConfigRollback(files.Target);

        var backup = Directory.GetFiles(files.DirectoryPath, "*.v2fl-rollback").Single();
        await Assert.That(File.GetUnixFileMode(backup)).IsEqualTo(ownerOnly);

        rollback.InstallCandidate(files.CreateCandidate());
        await Assert.That(File.GetUnixFileMode(files.Target)).IsEqualTo(ownerOnly);

        rollback.Finish(started: false);
        await Assert.That(File.GetUnixFileMode(files.Target)).IsEqualTo(ownerOnly);
    }

    private sealed class ConfigFiles : IDisposable
    {
        public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), $"v2fl-rollback-{Guid.NewGuid():N}");
        public string Target => Path.Combine(DirectoryPath, "config.json");
        public int BackupCount => Directory.GetFiles(DirectoryPath, "*.v2fl-rollback").Length;

        public ConfigFiles() => Directory.CreateDirectory(DirectoryPath);

        public string CreateCandidate()
        {
            var candidate = ConfigRollback.CandidatePath(Target);
            File.WriteAllText(candidate, "new-config");
            return candidate;
        }

        public void Dispose()
        {
            foreach (var file in Directory.GetFiles(DirectoryPath))
            {
                ConfigRollback.ClearReadOnly(file);
            }
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
