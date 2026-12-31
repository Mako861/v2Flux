namespace V2Flux.Core;

/// <summary>Token kinds for highlighting one line of the raw user-rules editor.</summary>
public enum UserRuleTokenKind
{
    RuleType,
    Value,
    PolicyDirect,
    PolicyReject,
    PolicyProxy,
    Flag,
    Comment,
    DisabledPrefix,
    DisabledRule,
    Invalid,
}

public readonly record struct UserRuleSpan(int Start, int Length, UserRuleTokenKind Kind);

/// <summary>
/// Pure lexical tokenizer for one raw-rules line. Mirrors the grammar of
/// UserRulesDocument: TYPE,VALUE,POLICY[,FLAGS], "# off: ..." disabled rules,
/// "#" and "//" comments. Kept free of UI dependencies so it can be tested.
/// </summary>
public static class UserRuleSyntax
{
    public static IReadOnlyList<UserRuleSpan> Tokenize(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return Array.Empty<UserRuleSpan>();
        var spans = new List<UserRuleSpan>(4);

        var start = 0;
        while (start < line.Length && char.IsWhiteSpace(line[start])) start++;
        var trimmedEnd = line.Length;
        while (trimmedEnd > start && char.IsWhiteSpace(line[trimmedEnd - 1])) trimmedEnd--;
        if (start >= trimmedEnd)
        {
            return spans;
        }

        var isComment = line[start] == '#'
            || (line[start] == '/' && start + 1 < line.Length && line[start + 1] == '/');
        if (isComment)
        {
            var markerLen = line[start] == '#' ? 1 : 2;
            var bodyStart = start + markerLen;
            while (bodyStart < line.Length && char.IsWhiteSpace(line[bodyStart])) bodyStart++;
            if (bodyStart + 4 <= line.Length
                && line.AsSpan(bodyStart, 4).Equals("off:", StringComparison.OrdinalIgnoreCase))
            {
                var prefixEnd = bodyStart + 4;
                spans.Add(new UserRuleSpan(start, prefixEnd - start, UserRuleTokenKind.DisabledPrefix));
                if (prefixEnd < line.Length)
                {
                    spans.Add(new UserRuleSpan(prefixEnd, line.Length - prefixEnd, UserRuleTokenKind.DisabledRule));
                }
                return spans;
            }
            spans.Add(new UserRuleSpan(start, trimmedEnd - start, UserRuleTokenKind.Comment));
            return spans;
        }

        // Regex rules take the policy from the LAST comma field; the regex body
        // itself may contain commas (^a{1,2}$, literal ",no-resolve") and has no
        // flags. Handle them before the generic CSV split.
        var firstComma = line.IndexOf(',', start, trimmedEnd - start);
        string ruleType = string.Empty;
        if (firstComma >= 0)
        {
            var typeEnd = firstComma;
            while (typeEnd > start && char.IsWhiteSpace(line[typeEnd - 1])) typeEnd--;
            ruleType = line[start..typeEnd];
            if (UserRuleTextParser.SupportedTypes.Contains(ruleType) && RuleValueUtil.IsRegexType(ruleType))
            {
                var lastComma = line.LastIndexOf(',', trimmedEnd - 1, trimmedEnd - start);
                if (lastComma > firstComma)
                {
                    var valueStart = firstComma + 1;
                    while (valueStart < lastComma && char.IsWhiteSpace(line[valueStart])) valueStart++;
                    var valueEnd = lastComma;
                    while (valueEnd > valueStart && char.IsWhiteSpace(line[valueEnd - 1])) valueEnd--;
                    var policyStart = lastComma + 1;
                    while (policyStart < trimmedEnd && char.IsWhiteSpace(line[policyStart])) policyStart++;
                    var policyEnd = trimmedEnd;
                    while (policyEnd > policyStart && char.IsWhiteSpace(line[policyEnd - 1])) policyEnd--;
                    if (valueStart < valueEnd && policyStart < policyEnd
                        && UserRulesDocument.TryNormalizePolicy(line[policyStart..policyEnd], out var regexPolicy))
                    {
                        var regexKind = regexPolicy switch
                        {
                            "DIRECT" => UserRuleTokenKind.PolicyDirect,
                            "REJECT" => UserRuleTokenKind.PolicyReject,
                            "PROXY" => UserRuleTokenKind.PolicyProxy,
                            _ => UserRuleTokenKind.Invalid,
                        };
                        if (regexKind != UserRuleTokenKind.Invalid)
                        {
                            spans.Add(new UserRuleSpan(start, typeEnd - start, UserRuleTokenKind.RuleType));
                            spans.Add(new UserRuleSpan(valueStart, valueEnd - valueStart, UserRuleTokenKind.Value));
                            spans.Add(new UserRuleSpan(policyStart, policyEnd - policyStart, regexKind));
                            return spans;
                        }
                    }
                }
                spans.Add(new UserRuleSpan(start, trimmedEnd - start, UserRuleTokenKind.Invalid));
                return spans;
            }
        }

        var trimmed = new List<(int Start, int End)>(4);
        var fieldStart = 0;
        for (var i = 0; i <= line.Length; i++)
        {
            if (i < line.Length && line[i] != ',') continue;
            var end = i;
            while (fieldStart < end && char.IsWhiteSpace(line[fieldStart])) fieldStart++;
            while (end > fieldStart && char.IsWhiteSpace(line[end - 1])) end--;
            trimmed.Add((fieldStart, end));
            fieldStart = i + 1;
        }

        static bool IsBlank((int Start, int End) span) => span.Start >= span.End;

        if (trimmed.Count < 3 || IsBlank(trimmed[0]) || IsBlank(trimmed[1]) || IsBlank(trimmed[2])
            || !UserRuleTextParser.SupportedTypes.Contains(ruleType))
        {
            spans.Add(new UserRuleSpan(start, trimmedEnd - start, UserRuleTokenKind.Invalid));
            return spans;
        }

        var policy = line[trimmed[2].Start..trimmed[2].End];
        var policyKind = UserRulesDocument.TryNormalizePolicy(policy, out var normalized)
            ? normalized switch
            {
                "DIRECT" => UserRuleTokenKind.PolicyDirect,
                "REJECT" => UserRuleTokenKind.PolicyReject,
                "PROXY" => UserRuleTokenKind.PolicyProxy,
                _ => UserRuleTokenKind.Invalid,
            }
            : UserRuleTokenKind.Invalid;
        if (policyKind == UserRuleTokenKind.Invalid)
        {
            spans.Add(new UserRuleSpan(start, trimmedEnd - start, UserRuleTokenKind.Invalid));
            return spans;
        }

        spans.Add(new UserRuleSpan(trimmed[0].Start, trimmed[0].End - trimmed[0].Start, UserRuleTokenKind.RuleType));
        spans.Add(new UserRuleSpan(trimmed[1].Start, trimmed[1].End - trimmed[1].Start, UserRuleTokenKind.Value));
        spans.Add(new UserRuleSpan(trimmed[2].Start, trimmed[2].End - trimmed[2].Start, policyKind));
        for (var i = 3; i < trimmed.Count; i++)
        {
            if (IsBlank(trimmed[i]))
            {
                continue;
            }
            var flag = line.AsSpan(trimmed[i].Start, trimmed[i].End - trimmed[i].Start);
            var kind = flag.Equals("no-resolve", StringComparison.OrdinalIgnoreCase)
                && RuleValueUtil.SupportsNoResolve(ruleType)
                ? UserRuleTokenKind.Flag
                : UserRuleTokenKind.Invalid;
            spans.Add(new UserRuleSpan(trimmed[i].Start, trimmed[i].End - trimmed[i].Start, kind));
        }
        return spans;
    }
}
