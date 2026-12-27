using System.Net.Http.Headers;
using System.Text.Json;
using V2Flux.Core;

namespace V2Flux.Integration;

// A successful PUT confirms acceptance. Read back the live table before
// reporting that the editor's rules were installed at their intended position.
internal sealed record MihomoRuleCheck(int Count, int Start, IReadOnlyList<UserRule> Rules)
{
    private IReadOnlyList<UserRule> Subscription { get; init; } = [];
    private IReadOnlyList<UserRule> ExpectedOrder { get; init; } = [];

    internal static MihomoRuleCheck Create(MihomoGenerationInput input, int count)
    {
        var global = input.Mode == MihomoMode.Global;
        var rules = global ? input.GlobalUserRules : input.UserRules;
        var lines = input.ConvertedRules.Lines;
        var active = rules?.Where(rule => rule.Enabled).ToArray() ?? [];

        if (global)
        {
            // Global mode keeps user rules contiguous right before MATCH.
            return new(count, count - 1 - active.Length, active)
            {
                Subscription = [],
                ExpectedOrder = active
            };
        }

        var upRules = active.Where(rule => rule.Placement == UserRulePlacement.Top).ToArray();
        var downRules = active.Where(rule => rule.Placement == UserRulePlacement.Bottom).ToArray();
        var hasUpMarker = lines.Contains(XrayRuleConverter.UserUpRulesInsertion);
        var hasDownMarker = lines.Contains(XrayRuleConverter.UserDownRulesInsertion);
        var hasLegacyMarker = lines.Contains(XrayRuleConverter.UserRulesInsertion);

        var expected = new List<UserRule>();
        var firstUserStart = -1;
        void AppendExpectedUser(IReadOnlyList<UserRule> block)
        {
            if (block.Count > 0 && firstUserStart < 0)
            {
                firstUserStart = expected.Count;
            }
            expected.AddRange(block);
        }

        if (!hasUpMarker && !hasLegacyMarker)
        {
            AppendExpectedUser(upRules);
        }
        foreach (var line in lines)
        {
            if (line == XrayRuleConverter.UserUpRulesInsertion)
            {
                AppendExpectedUser(upRules);
            }
            else if (line == XrayRuleConverter.UserDownRulesInsertion)
            {
                AppendExpectedUser(downRules);
            }
            else if (line == XrayRuleConverter.UserRulesInsertion)
            {
                if (!hasUpMarker)
                {
                    AppendExpectedUser(upRules);
                }
            }
            else if (!line.StartsWith('#'))
            {
                expected.Add(ReadRule(line));
            }
        }
        if (!hasDownMarker)
        {
            AppendExpectedUser(downRules);
        }

        var firstIndex = count - 1 - expected.Count;
        var startIndex = firstUserStart >= 0 ? firstIndex + firstUserStart : Math.Max(0, count - 1);
        return new(count, startIndex, active)
        {
            Subscription = lines.Where(line => !line.StartsWith('#')).Select(ReadRule).ToArray(),
            ExpectedOrder = expected
        };
    }

    // Logical expressions and regexes can contain commas in the middle.
    private static UserRule ReadRule(string line)
    {
        if (line.EndsWith(",no-resolve", StringComparison.Ordinal)) line = line[..^11];
        var first = line.IndexOf(',');
        var last = line.LastIndexOf(',');
        return new(line[..first], line[(first + 1)..last], line[(last + 1)..]);
    }

    internal async Task<bool> VerifyAsync(int port, string secret, CancellationToken token = default)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        var body = await client.GetByteArrayAsync($"http://127.0.0.1:{port}/rules", token);
        using var json = JsonDocument.Parse(body);
        return Matches(json.RootElement.GetProperty("rules"));
    }

    internal bool Matches(JsonElement table)
    {
        var expectedList = ExpectedOrder.Count > 0 || Rules.Count == 0
            ? ExpectedOrder
            : Subscription.Concat(Rules).ToArray();
        var first = Count - 1 - expectedList.Count;
        if (table.GetArrayLength() != Count || first < 0 || Start < first || (Rules.Count > 0 && Start >= Count))
        {
            return false;
        }
        for (var i = 0; i < expectedList.Count; i++)
        {
            var live = table[first + i];
            var expected = expectedList[i];
            if (live.GetProperty("proxy").GetString() != expected.Policy)
            {
                return false;
            }
            if (live.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Object
                && extra.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True)
            {
                return false;
            }

            // Mihomo canonicalizes network ranges and ports on load.
            if (expected.Type.StartsWith("PROCESS-") || expected.Type.StartsWith("DOMAIN"))
            {
                var type = expected.Type.Replace("-", "");
                if (!string.Equals(type, live.GetProperty("type").GetString(), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(expected.Value, live.GetProperty("payload").GetString(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
