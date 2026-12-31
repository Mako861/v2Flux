using System.IO.Compression;
using AmazTool;
using ServiceLib.V2Flux.Application;

namespace V2Flux.Tests;

public class LocalGuiArchiveUpdateTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2flux-local-upd-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string CreateZip(string dir, string name, params (string EntryPath, string Content)[] entries)
    {
        var zipPath = Path.Combine(dir, name);
        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var (entryPath, content) in entries)
        {
            var entry = archive.CreateEntry(entryPath);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }
        return zipPath;
    }

    [Test]
    public async Task ValidateArchiveAcceptsRootPayload()
    {
        var dir = CreateTempDir();
        try
        {
            var zip = CreateZip(dir, "valid-root.zip", ("v2Flux.exe", "stub"), ("v2Flux.dll", "stub"));
            var result = LocalGuiArchiveUpdate.ValidateArchive(zip);
            await Assert.That(result.IsValid).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task ValidateArchiveAcceptsSingleNestedFolderPayload()
    {
        var dir = CreateTempDir();
        try
        {
            var zip = CreateZip(dir, "valid-nested.zip", ("v2Flux-windows-64/v2Flux.exe", "stub"));
            var result = LocalGuiArchiveUpdate.ValidateArchive(zip);
            await Assert.That(result.IsValid).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task ValidateArchiveRejectsMissingAndCorruptFiles()
    {
        var dir = CreateTempDir();
        try
        {
            var missing = LocalGuiArchiveUpdate.ValidateArchive(Path.Combine(dir, "missing.zip"));
            await Assert.That(missing.IsValid).IsFalse();

            var corruptPath = Path.Combine(dir, "corrupt.zip");
            await File.WriteAllTextAsync(corruptPath, "not a zip archive");
            var corrupt = LocalGuiArchiveUpdate.ValidateArchive(corruptPath);
            await Assert.That(corrupt.IsValid).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task ValidateArchiveRejectsMissingBinaryAndPathTraversal()
    {
        var dir = CreateTempDir();
        try
        {
            var noBinary = CreateZip(dir, "no-bin.zip", ("readme.txt", "hello"));
            await Assert.That(LocalGuiArchiveUpdate.ValidateArchive(noBinary).IsValid).IsFalse();

            var traversal = CreateZip(dir, "traversal.zip", ("../v2Flux.exe", "evil"));
            await Assert.That(LocalGuiArchiveUpdate.ValidateArchive(traversal).IsValid).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task StageArchiveAsyncCopiesWithoutModifyingSource()
    {
        var dir = CreateTempDir();
        var tempDir = CreateTempDir();
        try
        {
            var sourceZip = CreateZip(dir, "source.zip", ("v2Flux.exe", "payload-123"));
            var staged = await LocalGuiArchiveUpdate.StageArchiveAsync(sourceZip, tempDir);

            await Assert.That(File.Exists(sourceZip)).IsTrue();
            await Assert.That(File.Exists(staged)).IsTrue();
            await Assert.That(staged).IsNotEqualTo(sourceZip);

            var sourceBytes = await File.ReadAllBytesAsync(sourceZip);
            var stagedBytes = await File.ReadAllBytesAsync(staged);
            await Assert.That(stagedBytes.SequenceEqual(sourceBytes)).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task StageArchiveAsyncDeletesPartialFileWhenCopyIsCancelled()
    {
        var dir = CreateTempDir();
        var tempDir = CreateTempDir();
        try
        {
            var sourceZip = CreateZip(dir, "source.zip", ("v2Flux.exe", new string('x', 2_000_000)));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.That(async () => await LocalGuiArchiveUpdate.StageArchiveAsync(sourceZip, tempDir, cts.Token))
                .Throws<OperationCanceledException>();
            await Assert.That(Directory.GetFiles(tempDir)).IsEmpty();
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task ValidateArchiveRejectsOversizedExpandedContent()
    {
        var dir = CreateTempDir();
        try
        {
            var path = CreateZip(dir, "large.zip", ("v2Flux.exe", "abcd"), ("data", "1234"));
            await Assert.That(LocalGuiArchiveUpdate.ValidateArchive(path, 8).IsValid).IsTrue();
            await Assert.That(LocalGuiArchiveUpdate.ValidateArchive(path, 7).IsValid).IsFalse();

            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                archive.CreateEntry("link").ExternalAttributes = unchecked((int)0xA1FF0000);
            }
            await Assert.That(LocalGuiArchiveUpdate.ValidateArchive(path).IsValid).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task SameVersionArchivePassesValidationAndAppliesWithoutVersionBump()
    {
        var dir = CreateTempDir();
        var installDir = CreateTempDir();
        try
        {
            var currentExe = Path.Combine(installDir, "v2Flux.exe");
            var currentUpdater = Path.Combine(installDir, "AmazTool.exe");
            var currentManifest = Path.Combine(installDir, "RELEASE_INPUTS.json");
            await File.WriteAllTextAsync(currentExe, "v1.0.0-build-a");
            await File.WriteAllTextAsync(currentUpdater, "updater-v1.0.0-a");
            await File.WriteAllTextAsync(currentManifest, "{\"version\":\"1.0.0\"}");

            var sameVersionZip = CreateZip(
                dir,
                "v2Flux-windows-64-desktop.zip",
                ("v2Flux-windows-64/v2Flux.exe", "v1.0.0-build-b"),
                ("v2Flux-windows-64/AmazTool.exe", "updater-v1.0.0-b"),
                ("v2Flux-windows-64/RELEASE_INPUTS.json", "{\"version\":\"1.0.0\"}"));

            var validation = LocalGuiArchiveUpdate.ValidateArchive(sameVersionZip);
            await Assert.That(validation.IsValid).IsTrue();

            using var archive = ZipFile.OpenRead(sameVersionZip);
            var stopped = false;
            UpgradeFileTransaction.Apply(archive, installDir, currentUpdater, () => stopped = true);

            await Assert.That(stopped).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(currentExe)).IsEqualTo("v1.0.0-build-b");
            await Assert.That(await File.ReadAllTextAsync(currentUpdater)).IsEqualTo("updater-v1.0.0-b");
            await Assert.That(await File.ReadAllTextAsync(currentManifest)).IsEqualTo("{\"version\":\"1.0.0\"}");
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(installDir, true);
        }
    }

    [Test]
    public async Task CleanupUpdateArchivesRemovesMarkerAndOldArchivesWhilePreservingKeepAndUnrelatedFiles()
    {
        var tempDir = CreateTempDir();
        try
        {
            var markerZip = Path.Combine(tempDir, "custom-launched-update.zip");
            var staleLocal = Path.Combine(tempDir, $"{LocalGuiArchiveUpdate.LocalArchivePrefix}{Guid.NewGuid():N}.zip");
            var staleGithub = Path.Combine(tempDir, $"{LocalGuiArchiveUpdate.GitHubArchivePrefix}{Guid.NewGuid():N}.zip");
            var legacyGuid = Path.Combine(tempDir, $"{Guid.NewGuid():N}.zip");
            var keepZip = Path.Combine(tempDir, $"{LocalGuiArchiveUpdate.LocalArchivePrefix}{Guid.NewGuid():N}.zip");
            var unrelatedZip = Path.Combine(tempDir, "backup-user.zip");

            foreach (var p in new[] { markerZip, staleLocal, staleGithub, legacyGuid, keepZip, unrelatedZip })
            {
                await File.WriteAllTextAsync(p, "zip-stub");
                File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-5));
            }
            LocalGuiArchiveUpdate.RecordLaunchedArchive(tempDir, markerZip);

            var deleted = LocalGuiArchiveUpdate.CleanupUpdateArchives(tempDir, keepArchivePath: keepZip);

            await Assert.That(deleted).IsEqualTo(4);
            await Assert.That(File.Exists(markerZip)).IsFalse();
            await Assert.That(File.Exists(staleLocal)).IsFalse();
            await Assert.That(File.Exists(staleGithub)).IsFalse();
            await Assert.That(File.Exists(legacyGuid)).IsFalse();
            await Assert.That(File.Exists(keepZip)).IsTrue();
            await Assert.That(File.Exists(unrelatedZip)).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Test]
    public async Task StageArchiveAsyncCleansPreviousUpdateArchivesBeforeCopying()
    {
        var dir = CreateTempDir();
        var tempDir = CreateTempDir();
        try
        {
            var previousStaged = Path.Combine(tempDir, $"{LocalGuiArchiveUpdate.LocalArchivePrefix}{Guid.NewGuid():N}.zip");
            await File.WriteAllTextAsync(previousStaged, "old");

            var sourceZip = CreateZip(dir, "source.zip", ("v2Flux.exe", "new-payload"));
            var staged = await LocalGuiArchiveUpdate.StageArchiveAsync(sourceZip, tempDir);

            await Assert.That(File.Exists(previousStaged)).IsFalse();
            await Assert.That(File.Exists(staged)).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, true);
            Directory.Delete(tempDir, true);
        }
    }
}
