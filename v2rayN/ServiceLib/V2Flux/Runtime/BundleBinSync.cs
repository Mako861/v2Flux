#nullable enable
using System.Security.Cryptography;

namespace ServiceLib.V2Flux.Runtime;

/// <summary>
/// Keeps the external storage bin/ directory in sync with a packaged app bundle
/// (for example macOS .app with NotStoreConfigHere.txt) by tracking a version +
/// RELEASE_INPUTS.json stamp instead of leaving old binaries forever.
/// </summary>
internal static class BundleBinSync
{
    internal const string StampFileName = ".bundle-version";

    internal static void SyncBundleBin(string fromPath, string toPath, string? stampSourceDir = null, string? version = null)
    {
        if (string.IsNullOrWhiteSpace(fromPath) || string.IsNullOrWhiteSpace(toPath) || !Directory.Exists(fromPath))
        {
            return;
        }

        var stampPath = Path.Combine(toPath, StampFileName);
        var currentStamp = ComputeStamp(stampSourceDir ?? Utils.GetBaseDirectory(), version ?? Utils.GetVersionInfoFull(), fromPath);
        var previousStamp = ReadStamp(stampPath);
        var overwrite = !string.Equals(previousStamp, currentStamp, StringComparison.Ordinal);

        FileUtils.CopyDirectory(fromPath, toPath, true, overwrite);
        if (overwrite && AllFilesCopied(fromPath, toPath))
        {
            try
            {
                Directory.CreateDirectory(toPath);
                File.WriteAllText(stampPath, currentStamp + "\n");
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"BundleBinSync: failed to write {StampFileName}: {ex.GetType().Name}");
            }
        }
    }

    internal static string ComputeStamp(string sourceDir, string version, string? binSourceDir = null)
    {
        var inputsHash = "none";
        try
        {
            var inputsPath = Path.Combine(sourceDir, "RELEASE_INPUTS.json");
            if (File.Exists(inputsPath))
            {
                using var stream = File.OpenRead(inputsPath);
                inputsHash = Convert.ToHexString(SHA256.HashData(stream));
            }
            else if (!string.IsNullOrWhiteSpace(binSourceDir) && Directory.Exists(binSourceDir))
            {
                var sb = new StringBuilder();
                foreach (var file in Directory.EnumerateFiles(binSourceDir, "*", SearchOption.AllDirectories)
                             .OrderBy(p => Path.GetRelativePath(binSourceDir, p), StringComparer.Ordinal))
                {
                    var info = new FileInfo(file);
                    sb.Append(Path.GetRelativePath(binSourceDir, file).Replace('\\', '/'))
                        .Append('|')
                        .Append(info.Length)
                        .Append('|')
                        .Append(info.LastWriteTimeUtc.Ticks)
                        .Append('\n');
                }
                if (sb.Length > 0)
                {
                    inputsHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"BundleBinSync: failed to compute stamp: {ex.GetType().Name}");
        }
        return $"{version.Trim()}|{inputsHash}";
    }

    private static bool AllFilesCopied(string fromPath, string toPath)
    {
        try
        {
            foreach (var srcFile in Directory.EnumerateFiles(fromPath, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(fromPath, srcFile);
                var dstFile = Path.Combine(toPath, rel);
                if (!File.Exists(dstFile) || new FileInfo(srcFile).Length != new FileInfo(dstFile).Length)
                {
                    Logging.SaveLog($"BundleBinSync: copy incomplete for {rel}; deferring {StampFileName} update");
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"BundleBinSync: failed to verify copied files: {ex.GetType().Name}");
            return false;
        }
    }

    private static string? ReadStamp(string stampPath)
    {
        try
        {
            return File.Exists(stampPath) ? File.ReadAllText(stampPath).Trim() : null;
        }
        catch
        {
            return null;
        }
    }
}
