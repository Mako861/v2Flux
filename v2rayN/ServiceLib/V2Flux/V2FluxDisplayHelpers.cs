#nullable enable
using System.Globalization;
using System.Text;

namespace ServiceLib.V2Flux;

public static class V2FluxDisplayHelpers
{
    /// <summary>
    /// Extracts the first regional-indicator flag emoji (two code points U+1F1E6..U+1F1FF)
    /// anywhere in a profile remark. Returns "?" when no flag emoji is present.
    /// </summary>
    public static string ExtractLeadingFlag(string? remark)
    {
        if (!TryFindFirstRegionalIndicators(remark, out var first, out var second, out _, out _))
        {
            return "?";
        }
        return string.Concat(first.ToString(), second.ToString());
    }

    /// <summary>
    /// Extracts the 2-letter uppercase ISO country code (e.g. "SE", "DE", "NL")
    /// from the first regional-indicator flag emoji anywhere in a remark, or null if absent.
    /// </summary>
    public static string? ExtractCountryCode(string? remark)
    {
        if (!TryFindFirstRegionalIndicators(remark, out var first, out var second, out _, out _))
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
    /// Strips the first regional-indicator flag emoji anywhere in the remark
    /// (collapsing adjacent whitespace) so the UI doesn't duplicate the flag text
    /// next to the colored vector flag icon.
    /// </summary>
    public static string StripLeadingFlag(string? remark)
    {
        if (string.IsNullOrWhiteSpace(remark))
        {
            return string.Empty;
        }

        if (!TryFindFirstRegionalIndicators(remark, out _, out _, out var startIndex, out var endIndex))
        {
            return remark.TrimStart();
        }

        var before = remark[..startIndex];
        var after = remark[endIndex..];
        var combined = before.Length > 0 && after.Length > 0 && char.IsWhiteSpace(before[^1]) && char.IsWhiteSpace(after[0])
            ? before + after.TrimStart()
            : before + after;
        var trimmed = combined.Trim();
        return string.IsNullOrEmpty(trimmed) ? remark.Trim() : trimmed;
    }

    private static bool TryFindFirstRegionalIndicators(string? remark, out Rune first, out Rune second, out int startIndex, out int endIndex)
    {
        first = default;
        second = default;
        startIndex = 0;
        endIndex = 0;

        if (string.IsNullOrEmpty(remark))
        {
            return false;
        }

        var span = remark.AsSpan();
        var i = 0;
        while (i < span.Length)
        {
            if (Rune.DecodeFromUtf16(span[i..], out var r1, out var len1) != System.Buffers.OperationStatus.Done)
            {
                i++;
                continue;
            }

            if (IsRegionalIndicator(r1))
            {
                var pos2 = i + len1;
                if (pos2 < span.Length
                    && Rune.DecodeFromUtf16(span[pos2..], out var r2, out var len2) == System.Buffers.OperationStatus.Done
                    && IsRegionalIndicator(r2))
                {
                    first = r1;
                    second = r2;
                    startIndex = i;
                    endIndex = pos2 + len2;
                    return true;
                }
            }

            i += len1;
        }

        return false;
    }

    private static bool IsRegionalIndicator(Rune rune)
        => rune.Value is >= 0x1F1E6 and <= 0x1F1FF;
}
