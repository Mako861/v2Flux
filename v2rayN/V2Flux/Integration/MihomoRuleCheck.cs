using System.Net.Http.Headers;
using System.Text.Json;
using V2Flux.Core;

namespace V2Flux.Integration;

// A successful PUT confirms acceptance. Read back the live table before
// reporting that the editor's rules were installed at their intended position.
internal sealed record MihomoRuleCheck(int Count, int Start, IReadOnlyList<UserRule> Rules)
{
    private IReadOnlyList<UserRule> Subscription { get; init; } = [];

    internal static MihomoRuleCheck Create(MihomoGenerationInput input, int count)
    {
        var global = input.Mode == MihomoMode.Global;
        var rules = global ? input.GlobalUserRules : input.UserRules;
        var lines = input.ConvertedRules.Lines;
        var marker = lines.IndexOf(XrayRuleConverter.UserRulesInsertion);
        var after = global || marker < 0 ? 0
            : lines.Skip(marker + 1).Count(line => !line.StartsWith('#'));
        var active = rules?.Where(rule => rule.Enabled).ToArray() ?? [];
        // The last rule is always MATCH.
        return new(count, count - 1 - after - active.Length, active)
        {
            Subscription = global ? [] : lines.Where(line => !line.StartsWith('#')).Select(ReadRule).ToArray()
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
        var first = Count - 1 - Rules.Count - Subscription.Count;
        if (table.GetArrayLength() != Count || first < 0 || Start < first || Start + Rules.Count >= Count)
        {
            return false;
        }
        var subscriptionIndex = 0;
        for (var index = first; index < Count - 1; index++)
        {
            var live = table[index];
            var expected = index >= Start && index < Start + Rules.Count
                ? Rules[index - Start] : Subscription[subscriptionIndex++];
            if (live.GetProperty("proxy").GetString() != expected.Policy)
            {
                return false;
            }
            if (live.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Object
                && extra.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True)
                return false;

            // Mihomo canonicalizes network ranges and ports on load.
            if (expected.Type.StartsWith("PROCESS-") || expected.Type.StartsWith("DOMAIN"))
            {
                var type = expected.Type.Replace("-", "");
                if (!string.Equals(type, live.GetProperty("type").GetString(), StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(expected.Value, live.GetProperty("payload").GetString(), StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }
        return true;
    }
}
