using ServiceLib.Common;

namespace V2Flux.KillSwitch;

/// <summary>
/// Marker file that survives a crash and tells the next start that OS rules may
/// be left behind. Contains only a timestamp, never secrets.
/// </summary>
internal static class GuardMarker
{
    private const string FileName = "v2flux-killswitch.armed";
    private const string PfTokenPrefix = "pf-token=";

    public static string MarkerPath => Utils.GetBinConfigPath(FileName);

    public static void Write(string? pfToken = null)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(MarkerPath)!);
            var content = string.IsNullOrWhiteSpace(pfToken)
                ? DateTime.UtcNow.ToString("O")
                : $"{DateTime.UtcNow:O}\n{PfTokenPrefix}{pfToken.Trim()}\n";
            File.WriteAllText(MarkerPath, content);
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux guard marker write failed: {ex.GetType().Name}");
            // A missing marker is not fatal: Windows uses a dynamic WFP session.
        }
    }

    public static string? ReadPfToken()
    {
        try
        {
            if (!File.Exists(MarkerPath))
            {
                return null;
            }
            foreach (var rawLine in File.ReadLines(MarkerPath))
            {
                var line = rawLine.Trim();
                if (line.StartsWith(PfTokenPrefix, StringComparison.Ordinal))
                {
                    var token = line[PfTokenPrefix.Length..].Trim();
                    return token.Length > 0 ? token : null;
                }
            }
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux guard marker read failed: {ex.GetType().Name}");
        }
        return null;
    }

    public static bool Exists()
    {
        try
        {
            if (File.Exists(MarkerPath))
            {
                return true;
            }
            var dir = System.IO.Path.GetDirectoryName(MarkerPath);
            return !string.IsNullOrEmpty(dir) && Directory.Exists(dir)
                && Directory.EnumerateFiles(dir, "*-killswitch.armed").Any();
        }
        catch (Exception ex) { ServiceLib.Common.Logging.SaveLog($"v2Flux guard marker lookup failed: {ex.GetType().Name}"); return false; }
    }

    public static void Delete()
    {
        try
        {
            if (File.Exists(MarkerPath)) File.Delete(MarkerPath);
            var dir = System.IO.Path.GetDirectoryName(MarkerPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                foreach (var marker in Directory.EnumerateFiles(dir, "*-killswitch.armed"))
                {
                    try { File.Delete(marker); } catch (Exception ex) { ServiceLib.Common.Logging.SaveLog($"v2Flux guard marker cleanup failed: {ex.GetType().Name}"); }
                }
            }
        }
        catch (Exception ex) { ServiceLib.Common.Logging.SaveLog($"v2Flux guard marker cleanup failed: {ex.GetType().Name}"); }
    }
}
