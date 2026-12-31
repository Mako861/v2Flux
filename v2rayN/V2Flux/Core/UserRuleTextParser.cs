using System.Text.RegularExpressions;

namespace V2Flux.Core;

/// <summary>
/// Parses the simple raw rule format edited in the v2Flux settings:
/// DOMAIN-SUFFIX,example.com,DIRECT
/// IP-CIDR,1.2.3.4/32,DIRECT,no-resolve
/// PROCESS-NAME,app.exe,PROXY
/// </summary>
public static class UserRuleTextParser
{
    public static readonly IReadOnlySet<string> SupportedTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "DOMAIN", "DOMAIN-SUFFIX", "DOMAIN-KEYWORD", "DOMAIN-WILDCARD", "DOMAIN-REGEX",
        "IP-CIDR", "IP-CIDR6", "IP-ASN", "SRC-IP-CIDR", "SRC-IP-ASN",
        "PROCESS-NAME", "PROCESS-NAME-REGEX", "PROCESS-NAME-WILDCARD",
        "PROCESS-PATH", "PROCESS-PATH-REGEX", "PROCESS-PATH-WILDCARD",
        "GEOIP", "SRC-GEOIP", "GEOSITE", "DST-PORT", "SRC-PORT", "NETWORK"
    };

    /// <summary>Policies accepted in the editor; normalized to Mihomo targets.</summary>
    public static readonly IReadOnlyList<string> SupportedPolicies = ["DIRECT", "REJECT", "PROXY", "XRAY", "→ Xray"];

    public static IReadOnlyList<UserRule> Parse(string? text, string proxyName)
    {
        var result = new List<UserRule>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var currentPlacement = UserRulePlacement.Top;
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.StartsWith('#') || raw.StartsWith("//", StringComparison.Ordinal))
            {
                var body = raw.StartsWith("//", StringComparison.Ordinal) ? raw[2..] : raw[1..];
                if (UserRulesDocument.TryParsePlacementMarker(body, out var sectionPlacement))
                {
                    currentPlacement = sectionPlacement;
                }
                continue;
            }

            // The editor and runtime use the same grammar. Runtime deliberately
            // tolerates legacy flags instead of discarding a whole rule.
            if (!UserRulesDocument.TryParseRule(raw, out var rule, out _, proxyName) ||
                !SupportedTypes.Contains(rule.Type) || rule.Value.Any(char.IsControl))
            {
                continue;
            }
            IReadOnlyList<string> flags = RuleValueUtil.SupportsNoResolve(rule.Type)
                ? rule.Flags?.Where(flag => flag == "no-resolve").ToList() ?? []
                : [];
            if (UserRulesDocument.Validate(rule with { Flags = flags }) is not null)
            {
                continue;
            }

            var value = rule.Value;
            if (RuleValueUtil.IsRegexType(rule.Type) &&
                (RuleValueUtil.HasRegexWhitespaceHazard(value) ||
                 !RuleValueUtil.TryNormalizeRegex(value, escapeWindowsPath: rule.Type == "PROCESS-PATH-REGEX", out value)))
            {
                continue;
            }

            result.Add(rule with
            {
                Value = value,
                Policy = rule.Policy.Equals("PROXY", StringComparison.OrdinalIgnoreCase) ? proxyName : rule.Policy,
                Flags = flags,
                Placement = currentPlacement
            });
        }

        return result;
    }
}

internal static class RuleValueUtil
{
    public static bool IsRegexType(string? type)
        => type?.Trim().ToUpperInvariant() is "DOMAIN-REGEX" or "PROCESS-NAME-REGEX" or "PROCESS-PATH-REGEX";

    /// <summary>
    /// Mihomo's rule parser trims every comma-separated field, so a regex body
    /// with leading/trailing spaces or spaces around commas cannot be preserved
    /// exactly. Such patterns are rejected instead of silently changed.
    /// </summary>
    public static bool HasRegexWhitespaceHazard(string body)
    {
        if (body.Length == 0)
        {
            return false;
        }
        if (char.IsWhiteSpace(body[0]) || char.IsWhiteSpace(body[^1]))
        {
            return true;
        }
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] != ',')
            {
                continue;
            }
            if ((i > 0 && char.IsWhiteSpace(body[i - 1])) || (i + 1 < body.Length && char.IsWhiteSpace(body[i + 1])))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>no-resolve is a valid parameter only for target IP/GEOIP/ASN matchers in Mihomo.</summary>
    public static bool SupportsNoResolve(string? type)
        => type?.Trim().ToUpperInvariant() is "IP-CIDR" or "IP-CIDR6" or "GEOIP" or "IP-ASN";

    public static bool IsWindowsDrivePath(string value)
        => value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/';

    // Wildcards and literal paths aren't regexes. YAML single quotes preserve
    // every backslash pasted from JSON, including redundant separators.
    public static string NormalizeProcessPath(string value)
        => IsWindowsDrivePath(value) ? Regex.Replace(value, @"[\\/]+", @"\") : value;

    public static bool TryNormalizeRegex(string value, bool escapeWindowsPath, out string pattern)
    {
        // Treat values beginning with a Windows drive root as literal process paths.
        // Explicit regexes can use an anchor before the drive letter.
        pattern = escapeWindowsPath && IsWindowsDrivePath(value) ? Regex.Escape(value) : value;
        try
        {
            _ = new Regex(pattern);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
