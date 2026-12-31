#nullable enable
using System.Globalization;

namespace ServiceLib.V2Flux;

/// <summary>Retains the application-owned daily text logs, including their archives.</summary>
public static class GuiLogRetention
{
    public static void Trim(string directory, long budgetBytes, string activeFileName)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }
        var files = new DirectoryInfo(directory).EnumerateFiles("*.txt")
            .Where(file => IsApplicationLog(file.Name))
            .OrderBy(file => file.LastWriteTimeUtc).ToArray();
        var total = files.Sum(file => file.Length);
        foreach (var file in files)
        {
            if (total <= budgetBytes)
            {
                break;
            }
            if (file.Name.Equals(activeFileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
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
        var rest = name.AsSpan(10, name.Length - 14);
        if (rest.IsEmpty)
        {
            return true;
        }
        // Session logs include a startup timestamp (e.g. 2026-12-22_21-50-00.txt or .01.txt).
        if (rest.Length >= 9 && rest[0] == '_'
            && TimeOnly.TryParseExact(rest[1..9], "HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return rest.Length == 9 || IsNumericArchiveSuffix(rest[9..]);
        }
        // NLog archives daily logs with a numeric suffix (e.g. 2026-12-20.01.txt).
        return IsNumericArchiveSuffix(rest);
    }

    private static bool IsNumericArchiveSuffix(ReadOnlySpan<char> suffix)
    {
        if (suffix.Length <= 1 || suffix[0] != '.')
        {
            return false;
        }
        foreach (var ch in suffix[1..])
        {
            if (!char.IsAsciiDigit(ch))
            {
                return false;
            }
        }
        return true;
    }
}
