using System.IO.Compression;
using AmazTool;

namespace V2Flux.Tests;

public class UpgradeFileTransactionTests
{
    [Test]
    public async Task InstallsPreparedPackageAndPreservesExistingCore()
    {
        var root = Path.Combine(Path.GetTempPath(), "v2flux-upgrade-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var updater = Path.Combine(root, "AmazTool.exe");
            File.WriteAllText(updater, "old updater");
            File.WriteAllText(Path.Combine(root, "app.dll"), "old app");
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            File.WriteAllText(Path.Combine(root, "bin", "core.exe"), "user core");
            using var stream = CreatePackage(("AmazTool.exe", "new updater"), ("app.dll", "new app"), ("bin/core.exe", "packaged core"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var stopped = false;

            UpgradeFileTransaction.Apply(archive, root, updater, () => stopped = true);

            await Assert.That(stopped).IsTrue();
            await Assert.That(File.ReadAllText(updater)).IsEqualTo("new updater");
            await Assert.That(File.ReadAllText(updater + ".tmp")).IsEqualTo("old updater");
            await Assert.That(File.ReadAllText(Path.Combine(root, "app.dll"))).IsEqualTo("new app");
            await Assert.That(File.ReadAllText(Path.Combine(root, "bin", "core.exe"))).IsEqualTo("user core");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task FailedReplacementRestoresAllPreviouslyReplacedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "v2flux-upgrade-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var updater = Path.Combine(root, "AmazTool.exe");
            File.WriteAllText(updater, "old updater");
            File.WriteAllText(Path.Combine(root, "app.dll"), "old app");
            using var stream = CreatePackage(("AmazTool.exe", "new updater"), ("app.dll", "new app"), ("blocked.dll", "blocked"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            await Assert.That(() => UpgradeFileTransaction.Apply(archive, root, updater,
                () => Directory.CreateDirectory(Path.Combine(root, "blocked.dll")))).Throws<IOException>();

            await Assert.That(File.ReadAllText(updater)).IsEqualTo("old updater");
            await Assert.That(File.Exists(updater + ".tmp")).IsFalse();
            await Assert.That(File.ReadAllText(Path.Combine(root, "app.dll"))).IsEqualTo("old app");
            await Assert.That(Directory.GetDirectories(root, ".v2flux-upgrade-*")).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static MemoryStream CreatePackage(params (string Path, string Content)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry("package/" + path).Open());
                writer.Write(content);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
