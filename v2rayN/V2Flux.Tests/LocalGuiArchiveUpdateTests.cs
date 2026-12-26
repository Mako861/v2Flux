using System.IO.Compression;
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
}
