using System.Globalization;

namespace ServiceLib.V2Flux;

/// <summary>Retains the application-owned daily text logs, including their archives.</summary>
public static class GuiLogRetention
{
    public static void Trim(string directory, long budgetBytes, string activeFileName)
    {
        if (!Directory.Exists(directory)) return;
        var files = new DirectoryInfo(directory).EnumerateFiles("*.txt")
            .Where(file => IsApplicationLog(file.Name))
            .OrderBy(file => file.LastWriteTimeUtc).ToArray();
        var total = files.Sum(file => file.Length);
        foreach (var file in files)
        {
            if (total <= budgetBytes) break;
            if (file.Name.Equals(activeFileName, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var length = file.Length;
                file.Delete();
                total -= length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A rotated log may still be open. Retry on the next maintenance pass.
            }
        }
    }

    private static bool IsApplicationLog(string name)
    {
        if (name.Length < 14 || !name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            || !DateOnly.TryParseExact(name[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        if (name.Length == 14) return true;
        // NLog archives daily logs with a numeric suffix (e.g. 2026-12-20.01.txt).
        var suffix = name.AsSpan(10, name.Length - 14);
        return suffix.Length > 1 && suffix[0] == '.' && suffix[1..].ToString().All(char.IsAsciiDigit);
    }
}
