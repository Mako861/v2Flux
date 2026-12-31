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
        var currentStamp = ComputeStamp(stampSourceDir ?? Utils.GetBaseDirectory(), version ?? Utils.GetVersionInfoFull());
        var previousStamp = ReadStamp(stampPath);
        var overwrite = !string.Equals(previousStamp, currentStamp, StringComparison.Ordinal);

        FileUtils.CopyDirectory(fromPath, toPath, true, overwrite);
        if (overwrite)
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

    internal static string ComputeStamp(string sourceDir, string version)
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
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"BundleBinSync: failed to hash RELEASE_INPUTS.json: {ex.GetType().Name}");
        }
        return $"{version.Trim()}|{inputsHash}";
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
