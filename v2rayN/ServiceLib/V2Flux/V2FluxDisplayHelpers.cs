using System.Globalization;
using System.Text;

namespace ServiceLib.V2Flux;

public static class V2FluxDisplayHelpers
{
    /// <summary>
    /// Extracts a leading regional-indicator flag emoji (two code points U+1F1E6..U+1F1FF)
    /// from a profile remark. Returns "?" when the remark does not start with a flag emoji.
    /// </summary>
    public static string ExtractLeadingFlag(string? remark)
    {
        if (!TryReadLeadingRegionalIndicators(remark, out var first, out var second, out _))
        {
            return "?";
        }
        return string.Concat(first.ToString(), second.ToString());
    }

    /// <summary>
    /// Extracts the 2-letter uppercase ISO country code (e.g. "SE", "DE", "NL")
    /// from a leading regional-indicator flag emoji in a remark, or null if absent.
    /// </summary>
    public static string? ExtractCountryCode(string? remark)
    {
        if (!TryReadLeadingRegionalIndicators(remark, out var first, out var second, out _))
        {
            return null;
        }
        var c1 = (char)('A' + (first.Value - 0x1F1E6));
        var c2 = (char)('A' + (second.Value - 0x1F1E6));
        return string.Create(2, (c1, c2), static (span, state) =>
        {
            span[0] = state.c1;
            span[1] = state.c2;
        });
    }

    /// <summary>
    /// Strips a leading regional-indicator flag emoji (and any whitespace right after it)
    /// so the UI doesn't display a duplicate monochrome "SE" next to the colored vector flag.
    /// </summary>
    public static string StripLeadingFlag(string? remark)
    {
        if (string.IsNullOrWhiteSpace(remark))
        {
            return string.Empty;
        }

        if (!TryReadLeadingRegionalIndicators(remark, out _, out _, out var endIndex))
        {
            return remark.TrimStart();
        }

        var rest = remark[endIndex..].TrimStart();
        return string.IsNullOrEmpty(rest) ? remark.TrimStart() : rest;
    }

    private static bool TryReadLeadingRegionalIndicators(string? remark, out Rune first, out Rune second, out int endIndex)
    {
        first = default;
        second = default;
        endIndex = 0;

        if (string.IsNullOrEmpty(remark))
        {
            return false;
        }

        var start = 0;
        while (start < remark.Length && char.IsWhiteSpace(remark[start]))
        {
            start++;
        }

        if (start >= remark.Length)
        {
            return false;
        }

        if (Rune.DecodeFromUtf16(remark.AsSpan(start), out var r1, out var len1) != System.Buffers.OperationStatus.Done
            || !IsRegionalIndicator(r1))
        {
            return false;
        }

        var pos2 = start + len1;
        if (pos2 >= remark.Length)
        {
            return false;
        }

        if (Rune.DecodeFromUtf16(remark.AsSpan(pos2), out var r2, out var len2) != System.Buffers.OperationStatus.Done
            || !IsRegionalIndicator(r2))
        {
            return false;
        }

        first = r1;
        second = r2;
        endIndex = pos2 + len2;
        return true;
    }

    private static bool IsRegionalIndicator(Rune rune)
        => rune.Value is >= 0x1F1E6 and <= 0x1F1FF;
}
