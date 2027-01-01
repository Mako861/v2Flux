using ServiceLib.V2Flux;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace V2Flux.Core;

/// <summary>Kind of a line in the user rules document.</summary>
public enum UserRuleEntryKind
{
    Rule,
    DisabledRule,
    Comment,
    Invalid
}

/// <summary>
/// One line of the user rules document. Rules keep their explicit enabled flag
/// so "off" survives a round-trip; comments and invalid lines are preserved.
/// </summary>
public sealed class UserRuleEntry
{
    public required UserRuleEntryKind Kind { get; set; }
    public UserRule? Rule { get; set; }
    public string? Comment { get; init; }
    public string? Raw { get; init; }
    public string? Error { get; set; }
    /// <summary>1-based line number in the raw document (0 when synthesized).</summary>
    public int LineNumber { get; init; }

    public bool Enabled => Kind == UserRuleEntryKind.Rule;
}

/// <summary>
/// Parses, validates and serializes the raw user rules text used by the visual
/// editor and by the Mihomo generator. Grammar: TYPE,VALUE,POLICY[,FLAGS] per
/// line; "# off: ..." keeps a disabled rule; other "#"/"//" lines are comments.
/// </summary>
public static class UserRulesDocument
{
    public const string DisabledPrefix = "# off:";
    public const string UpSectionMarker = "# USER_UP_RULES";
    public const string DownSectionMarker = "# USER_DOWN_RULES";
    private const int MaxCommentLength = 240;

    internal static bool TryParsePlacementMarker(string commentBody, out UserRulePlacement placement)
    {
        var trimmed = commentBody.Trim();
        if (trimmed.Equals("USER_UP_RULES", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("@section: up", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("@section:up", StringComparison.OrdinalIgnoreCase))
        {
            placement = UserRulePlacement.Top;
            return true;
        }
        if (trimmed.Equals("USER_DOWN_RULES", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("@section: down", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("@section:down", StringComparison.OrdinalIgnoreCase))
        {
            placement = UserRulePlacement.Bottom;
            return true;
        }
        placement = UserRulePlacement.Top;
        return false;
    }

    public static IReadOnlyList<UserRuleEntry> Parse(string? text, string proxyName)
    {
        var result = new List<UserRuleEntry>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var lineNumber = 0;
        var currentPlacement = UserRulePlacement.Top;
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            lineNumber++;
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
            {
                var body = line.StartsWith("//", StringComparison.Ordinal) ? line[2..] : line[1..];
                body = body.Trim();
                if (body.StartsWith("off:", StringComparison.OrdinalIgnoreCase))
                {
                    var rest = body[4..].Trim();
                    if (TryParseRule(rest, out var disabledRule, out var disabledError, proxyName))
                    {
                        disabledRule = disabledRule with { Enabled = false, Placement = currentPlacement };
                        result.Add(new UserRuleEntry
                        {
                            Kind = UserRuleEntryKind.DisabledRule,
                            Rule = disabledRule,
                            Error = Validate(disabledRule),
                            LineNumber = lineNumber,
                        });
                        continue;
                    }
                    // Preserve the exact raw line as an invalid entry: Serialize
                    // writes it back unchanged, so repeated formatting/import is
                    // idempotent and the error does not accumulate in a comment.
                    result.Add(new UserRuleEntry
                    {
                        Kind = UserRuleEntryKind.Invalid,
                        Raw = line,
                    Error = string.Format(V2FluxText.Get("RuleErrorDisabled"), disabledError),
                        LineNumber = lineNumber,
                    });
                    continue;
                }

                if (TryParsePlacementMarker(body, out var sectionPlacement))
                {
                    currentPlacement = sectionPlacement;
                    continue;
                }

                result.Add(new UserRuleEntry
                {
                    Kind = UserRuleEntryKind.Comment,
                    Comment = SanitizeComment(body),
                    LineNumber = lineNumber,
                });
                continue;
            }

            if (TryParseRule(line, out var rule, out var error, proxyName))
            {
                rule = rule with { Placement = currentPlacement };
                result.Add(new UserRuleEntry
                {
                    Kind = UserRuleEntryKind.Rule,
                    Rule = rule,
                    Error = Validate(rule),
                    LineNumber = lineNumber,
                });
            }
            else
            {
                result.Add(new UserRuleEntry
                {
                    Kind = UserRuleEntryKind.Invalid,
                    Raw = line,
                    Error = error,
                    LineNumber = lineNumber,
                });
            }
        }

        return result;
    }

    public static string Serialize(IEnumerable<UserRuleEntry> entries)
    {
        var builder = new StringBuilder();
        var currentPlacement = UserRulePlacement.Top;
        foreach (var entry in entries)
        {
            switch (entry.Kind)
            {
                case UserRuleEntryKind.Comment:
                    if (!string.IsNullOrWhiteSpace(entry.Comment))
                    {
                        builder.Append("# ").AppendLine(SanitizeComment(entry.Comment));
                    }
                    break;
                case UserRuleEntryKind.DisabledRule when entry.Rule is not null:
                    if (entry.Rule.Placement != currentPlacement)
                    {
                        currentPlacement = entry.Rule.Placement;
                        builder.AppendLine(currentPlacement == UserRulePlacement.Bottom ? DownSectionMarker : UpSectionMarker);
                    }
                    builder.Append(DisabledPrefix).Append(' ').AppendLine(ToRawLine(entry.Rule));
                    break;
                case UserRuleEntryKind.Rule when entry.Rule is not null:
                    if (entry.Rule.Placement != currentPlacement)
                    {
                        currentPlacement = entry.Rule.Placement;
                        builder.AppendLine(currentPlacement == UserRulePlacement.Bottom ? DownSectionMarker : UpSectionMarker);
                    }
                    builder.AppendLine(ToRawLine(entry.Rule));
                    break;
                case UserRuleEntryKind.Invalid:
                    if (!string.IsNullOrWhiteSpace(entry.Raw))
                    {
                        builder.AppendLine(SanitizeLine(entry.Raw));
                    }
                    break;
            }
        }
        return builder.ToString();
    }

    /// <summary>Returns a validation error, or null when the rule is acceptable.</summary>
    public static string? Validate(UserRule rule)
    {
        var type = rule.Type?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!UserRuleTextParser.SupportedTypes.Contains(type))
        {
            return string.Format(V2FluxText.Get("RuleErrorType"), type);
        }
        var value = rule.Value?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            return V2FluxText.Get("RuleErrorEmpty");
        }
        // Regex values may contain commas (e.g. ^a{1,2}$); other matchers use a
        // simple comma-separated raw syntax where a comma is ambiguous.
        if (XrayRuleConverter.HasUnsafeLineCharacters(rule.Value!) || (!RuleValueUtil.IsRegexType(type) && value.Contains(',')))
        {
            return V2FluxText.Get("RuleErrorCharacters");
        }
        if (value.Length > 512)
        {
            return V2FluxText.Get("RuleErrorLength");
        }
        if (!TryNormalizePolicy(rule.Policy, out _))
        {
            return V2FluxText.Get("RuleErrorPolicy") + rule.Policy;
        }
        if (rule.Flags is { Count: > 0 } && rule.Flags.Any(flag => !string.Equals(flag, "no-resolve", StringComparison.OrdinalIgnoreCase)))
        {
            return V2FluxText.Get("RuleErrorFlag");
        }
        if (rule.Flags is { Count: > 0 } && !RuleValueUtil.SupportsNoResolve(type))
        {
            return V2FluxText.Get("RuleErrorNoResolve");
        }

        return type switch
        {
            "IP-CIDR" => ValidateCidr(value, AddressFamily.InterNetwork),
            "SRC-IP-CIDR" => ValidateCidr(value, value.Contains(':') ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork),
            "IP-CIDR6" => ValidateCidr(value, AddressFamily.InterNetworkV6),
            "DST-PORT" or "SRC-PORT" => ValidatePort(value),
            "NETWORK" => value.ToLowerInvariant() is "tcp" or "udp" ? null : V2FluxText.Get("RuleErrorNetwork"),
            "DOMAIN" or "DOMAIN-SUFFIX" => ValidateDomain(value),
            "DOMAIN-WILDCARD" => !value.Any(char.IsWhiteSpace) ? null : V2FluxText.Get("RuleErrorWildcard"),
            "DOMAIN-KEYWORD" => value.Contains('.') || IsAlphaNumericText(value) ? null : V2FluxText.Get("RuleErrorKeyword"),
            "DOMAIN-REGEX" or "PROCESS-NAME-REGEX" or "PROCESS-PATH-REGEX" => ValidateRegex(type, value),
            "PROCESS-NAME" or "PROCESS-NAME-WILDCARD" or "PROCESS-PATH" or "PROCESS-PATH-WILDCARD" => ValidateProcess(value),
            "GEOIP" or "SRC-GEOIP" or "GEOSITE" => value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? null : V2FluxText.Get("RuleErrorGeo"),
            "IP-ASN" or "SRC-IP-ASN" => value.All(char.IsAsciiDigit) && uint.TryParse(value, out var asn) && asn > 0 ? null : V2FluxText.Get("RuleErrorAsn"),
            _ => null,
        };
    }

    public static bool TryNormalizePolicy(string? policy, out string normalized)
    {
        normalized = string.Empty;
        switch (policy?.Trim().ToUpperInvariant())
        {
            case "DIRECT":
                normalized = "DIRECT";
                return true;
            case "REJECT" or "BLOCK":
                normalized = "REJECT";
                return true;
            case "PROXY" or "XRAY" or "→ XRAY":
                normalized = "PROXY";
                return true;
            default:
                return false;
        }
    }

    internal static bool TryParseRule(string line, out UserRule rule, out string error, string? proxyName = null)
    {
        rule = null!;
        error = string.Empty;
        var firstComma = line.IndexOf(',');
        if (firstComma < 0)
        {
            error = V2FluxText.Get("RuleErrorFields");
            return false;
        }
        var type = line[..firstComma].Trim().ToUpperInvariant();
        if (type.Length == 0)
        {
            error = V2FluxText.Get("RuleErrorEmptyType");
            return false;
        }

        string value;
        string policyText;
        var flags = new List<string>();
        if (RuleValueUtil.IsRegexType(type))
        {
            // Mihomo regex rules take the policy as the LAST comma field; the
            // regex itself may contain commas (^a{1,2}$) and even ",no-resolve".
            // no-resolve is not supported on regex matchers, so there are no flags.
            var lastComma = line.LastIndexOf(',');
            if (lastComma <= firstComma)
            {
                error = V2FluxText.Get("RuleErrorFields");
                return false;
            }
            value = line[(firstComma + 1)..lastComma].Trim();
            policyText = line[(lastComma + 1)..].Trim();
        }
        else
        {
            var parts = line.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length < 3)
            {
                error = V2FluxText.Get("RuleErrorFields");
                return false;
            }
            value = parts[1];
            policyText = parts[2];
            // Keep every supplied flag: Validate reports unknown flags instead of
            // silently dropping them and changing the rule's semantics.
            flags = parts.Skip(3)
                .Where(flag => flag.Length > 0)
                .Select(flag => flag.ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (value.Length == 0)
        {
            error = V2FluxText.Get("RuleErrorEmpty");
            return false;
        }
        if (!string.IsNullOrWhiteSpace(proxyName) && string.Equals(proxyName, policyText, StringComparison.OrdinalIgnoreCase)
            && !TryNormalizePolicy(policyText, out _))
            policyText = "PROXY";
        if (!TryNormalizePolicy(policyText, out var policy))
        {
            error = V2FluxText.Get("RuleErrorPolicy") + policyText;
            return false;
        }
        if (type is "PROCESS-PATH" or "PROCESS-PATH-WILDCARD")
            value = RuleValueUtil.NormalizeProcessPath(value);
        rule = new UserRule(type, value, policy, flags);
        return true;
    }

    private static string ToRawLine(UserRule rule)
    {
        var flags = rule.Flags is { Count: > 0 } ? "," + string.Join(',', rule.Flags) : string.Empty;
        var policy = TryNormalizePolicy(rule.Policy, out var normalized) ? normalized : rule.Policy.Trim().ToUpperInvariant();
        return $"{rule.Type.Trim().ToUpperInvariant()},{rule.Value.Trim()},{policy}{flags}";
    }

    private static string SanitizeComment(string? comment)
    {
        var text = SanitizeLine(comment ?? string.Empty);
        return text.Length <= MaxCommentLength ? text : text[..MaxCommentLength];
    }

    private static string SanitizeLine(string text)
        => new(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private static string? ValidateRegex(string type, string value)
    {
        if (type == "PROCESS-NAME-REGEX" &&
            (RuleValueUtil.IsWindowsDrivePath(value) || value.StartsWith('/') || value.StartsWith(@"\\", StringComparison.Ordinal)))
        {
            return V2FluxText.Get("RuleErrorPath");
        }

        if (RuleValueUtil.HasRegexWhitespaceHazard(value))
        {
            return V2FluxText.Get("RuleErrorRegexSpaces");
        }
        return RuleValueUtil.TryNormalizeRegex(value, escapeWindowsPath: type == "PROCESS-PATH-REGEX", out _)
            ? null
            : V2FluxText.Get("RuleErrorRegexSyntax");
    }

    private static string? ValidateCidr(string value, AddressFamily family)
    {
        var parts = value.Split('/', 2);
        if (parts.Length != 2)
        {
            return V2FluxText.Get("RuleErrorCidr");
        }
        if (parts[0].Contains('%') || !IPAddress.TryParse(parts[0], out var address) || address.AddressFamily != family
            || (family == AddressFamily.InterNetwork && parts[0] != address.ToString()))
        {
            return family == AddressFamily.InterNetwork ? V2FluxText.Get("RuleErrorIPv4") : V2FluxText.Get("RuleErrorIPv6");
        }
        var max = family == AddressFamily.InterNetwork ? 32 : 128;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix > max)
        {
            return string.Format(V2FluxText.Get("RuleErrorPrefix"), max);
        }
        return null;
    }

    private static string? ValidatePort(string value)
    {
        var range = value.Split('-');
        if (range.Length is not (1 or 2))
        {
            return V2FluxText.Get("RuleErrorPortRange");
        }
        foreach (var token in range)
        {
            if (!ushort.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port == 0)
            {
                return V2FluxText.Get("RuleErrorPort");
            }
        }
        if (range.Length == 2 && ushort.Parse(range[0], CultureInfo.InvariantCulture) > ushort.Parse(range[1], CultureInfo.InvariantCulture))
        {
            return V2FluxText.Get("RuleErrorRange");
        }
        return null;
    }

    private static string? ValidateDomain(string value)
    {
        if (value.Contains(':') || value.Contains('/') || value.Contains(' ') || value.Contains('*'))
        {
            return V2FluxText.Get("RuleErrorDomain");
        }
        return IsAlphaNumericText(value.Replace('.', ' ').Replace('-', ' ').Replace('_', ' ')) ? null : V2FluxText.Get("RuleErrorDomainCharacters");
    }

    private static string? ValidateProcess(string value)
        => value.Any(c => char.IsControl(c) || c is ',' or '"') ? V2FluxText.Get("RuleErrorProcess") : null;

    private static bool IsAlphaNumericText(string value)
        => value.All(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '*');
}
