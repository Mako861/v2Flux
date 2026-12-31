using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using V2Flux.Core;

namespace V2Flux.Integration;

// A successful PUT confirms acceptance. Read back the full live table before
// reporting that the generated rules (including system rules, subscription
// rules, user rules, and final MATCH) are installed in exact order.
internal sealed record MihomoRuleCheck(int Count, int Start, IReadOnlyList<UserRule> Rules)
{
    internal IReadOnlyList<MihomoExpectedRule> ExpectedRules { get; init; } = [];

    internal static MihomoRuleCheck Create(MihomoGenerationInput input, IReadOnlyList<MihomoExpectedRule> expectedRules)
    {
        var global = input.Mode == MihomoMode.Global;
        var rules = global ? input.GlobalUserRules : input.UserRules;
        var active = rules?.Where(rule => rule.Enabled).ToArray() ?? [];
        var firstUserStart = -1;
        for (var i = 0; i < expectedRules.Count; i++)
        {
            if (expectedRules[i].IsUserRule)
            {
                firstUserStart = i;
                break;
            }
        }
        var startIndex = firstUserStart >= 0 ? firstUserStart : Math.Max(0, expectedRules.Count - 1);
        return new(expectedRules.Count, startIndex, active)
        {
            ExpectedRules = expectedRules
        };
    }

    private static readonly HttpClient SharedRulesClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    internal static async Task<JsonDocument> FetchLiveRulesAsync(int port, string secret, CancellationToken token = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(4));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/rules");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        using var response = await SharedRulesClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token);
        return JsonDocument.Parse(body);
    }

    internal async Task<bool> VerifyAsync(int port, string secret, CancellationToken token = default)
    {
        using var json = await FetchLiveRulesAsync(port, secret, token);
        return json.RootElement.TryGetProperty("rules", out var rules) && Matches(rules);
    }

    internal bool Matches(JsonElement table)
    {
        if (table.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        if (Count <= 0 || ExpectedRules.Count != Count || table.GetArrayLength() != Count)
        {
            return false;
        }
        if (Start < 0 || (Rules.Count > 0 && Start >= Count))
        {
            return false;
        }

        for (var i = 0; i < ExpectedRules.Count; i++)
        {
            var live = table[i];
            var expected = ExpectedRules[i];
            if (live.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (!live.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            var liveType = typeEl.GetString();
            if (string.IsNullOrWhiteSpace(liveType))
            {
                return false;
            }
            if (!live.TryGetProperty("proxy", out var proxyEl) || proxyEl.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            var liveProxy = proxyEl.GetString();
            if (liveProxy is null || !PoliciesMatch(expected.Policy, liveProxy))
            {
                return false;
            }
            if (live.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Object
                && extra.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True)
            {
                return false;
            }
            if (!TypesMatch(expected.Type, liveType))
            {
                return false;
            }

            var livePayload = live.TryGetProperty("payload", out var payloadEl) && payloadEl.ValueKind == JsonValueKind.String
                ? payloadEl.GetString() ?? string.Empty
                : string.Empty;
            if (!PayloadsMatch(expected.Type, expected.Payload, livePayload))
            {
                return false;
            }
        }
        return true;
    }

    private static bool PoliciesMatch(string expected, string live)
    {
        if (UserRulesDocument.TryNormalizePolicy(expected, out var normalizedExpected))
        {
            return UserRulesDocument.TryNormalizePolicy(live, out var normalizedLive)
                && string.Equals(normalizedExpected, normalizedLive, StringComparison.Ordinal);
        }
        return string.Equals(expected, live, StringComparison.Ordinal);
    }

    private static bool TypesMatch(string expectedType, string liveType)
    {
        var expected = expectedType.Replace("-", "", StringComparison.Ordinal);
        var live = liveType.Replace("-", "", StringComparison.Ordinal);
        if (string.Equals(expected, live, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        // Mihomo reports IP-CIDR6 as "IPCIDR" and SRC-IP-CIDR6 as "SrcIPCIDR".
        if (string.Equals(expected, "IPCIDR6", StringComparison.OrdinalIgnoreCase)
            && string.Equals(live, "IPCIDR", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (string.Equals(expected, "SRCIPCIDR6", StringComparison.OrdinalIgnoreCase)
            && string.Equals(live, "SRCIPCIDR", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    private static bool PayloadsMatch(string ruleType, string expectedPayload, string livePayload)
    {
        var normalizedType = ruleType.ToUpperInvariant();
        var expected = expectedPayload.Trim();
        var live = livePayload.Trim();

        switch (normalizedType)
        {
            case "MATCH":
                return live.Length == 0;
            case "IP-CIDR":
            case "IP-CIDR6":
            case "SRC-IP-CIDR":
            case "SRC-IP-CIDR6":
                return TryParseCanonicalCidr(expected, out var expFamily, out var expNet, out var expPrefix)
                    && TryParseCanonicalCidr(live, out var liveFamily, out var liveNet, out var livePrefix)
                    && expFamily == liveFamily
                    && expPrefix == livePrefix
                    && expNet.AsSpan().SequenceEqual(liveNet);
            case "DST-PORT":
            case "SRC-PORT":
            case "IN-PORT":
                return string.Equals(NormalizePort(expected), NormalizePort(live), StringComparison.Ordinal);
            case "DOMAIN-REGEX":
            case "PROCESS-PATH-REGEX":
            case "PROCESS-NAME-REGEX":
                return string.Equals(expected, live, StringComparison.Ordinal);
            case "AND":
            case "OR":
            case "NOT":
                return live.Length > 0
                    && string.Equals(NormalizeCompositePayload(expected), NormalizeCompositePayload(live), StringComparison.OrdinalIgnoreCase);
            default:
                return string.Equals(expected, live, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string NormalizePort(string value)
    {
        var dash = value.IndexOf('-');
        if (dash > 0 && dash == value.LastIndexOf('-'))
        {
            var left = value[..dash].Trim();
            var right = value[(dash + 1)..].Trim();
            if (left.Length > 0 && string.Equals(left, right, StringComparison.Ordinal))
            {
                return left;
            }
        }
        return value;
    }

    private static string NormalizeCompositePayload(string payload)
    {
        var sb = new StringBuilder(payload.Length);
        var i = 0;
        while (i < payload.Length)
        {
            if (payload[i] == '(')
            {
                var depth = 0;
                var end = -1;
                var hasNestedParen = false;
                for (var j = i; j < payload.Length; j++)
                {
                    if (payload[j] == '(')
                    {
                        depth++;
                        if (j > i) hasNestedParen = true;
                    }
                    else if (payload[j] == ')')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            end = j;
                            break;
                        }
                    }
                }
                if (end > i + 1 && !hasNestedParen)
                {
                    var clause = payload[(i + 1)..end];
                    sb.Append('(');
                    sb.Append(NormalizeLeafClause(clause));
                    sb.Append(')');
                    i = end + 1;
                    continue;
                }
            }
            sb.Append(payload[i]);
            i++;
        }
        return sb.ToString();
    }

    private static string NormalizeLeafClause(string clause)
    {
        var comma = clause.IndexOf(',');
        if (comma <= 0)
        {
            return clause.Trim();
        }
        var rawType = clause[..comma].Trim().ToUpperInvariant();
        var rawValue = clause[(comma + 1)..].Trim();
        var normalizedType = rawType switch
        {
            "IP-CIDR6" => "IP-CIDR",
            "SRC-IP-CIDR6" => "SRC-IP-CIDR",
            _ => rawType,
        };
        var normalizedValue = normalizedType switch
        {
            "DST-PORT" or "SRC-PORT" or "IN-PORT" => NormalizePort(rawValue),
            "IP-CIDR" or "SRC-IP-CIDR" when TryParseCanonicalCidr(rawValue, out _, out var net, out var prefix)
                => $"{new IPAddress(net)}/{prefix}",
            _ => rawValue,
        };
        return $"{normalizedType},{normalizedValue}";
    }

    private static bool TryParseCanonicalCidr(string value, out AddressFamily family, out byte[] maskedBytes, out int prefixLength)
    {
        family = AddressFamily.Unknown;
        maskedBytes = [];
        prefixLength = 0;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }
        var slash = value.IndexOf('/');
        string ipText;
        if (slash < 0)
        {
            ipText = value;
            prefixLength = -1;
        }
        else
        {
            if (slash != value.LastIndexOf('/'))
            {
                return false;
            }
            ipText = value[..slash].Trim();
            if (!int.TryParse(value[(slash + 1)..].Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out prefixLength))
            {
                return false;
            }
        }

        if (!IPAddress.TryParse(ipText, out var address))
        {
            return false;
        }

        // Normalize IPv4-mapped IPv6 addresses only when input was actually IPv6.
        var bytes = address.GetAddressBytes();
        var maxBits = bytes.Length * 8;
        if (prefixLength < 0)
        {
            prefixLength = maxBits;
        }
        if (prefixLength > maxBits)
        {
            return false;
        }

        var fullBytes = prefixLength / 8;
        var remBits = prefixLength % 8;
        for (var i = fullBytes; i < bytes.Length; i++)
        {
            if (i == fullBytes && remBits > 0)
            {
                bytes[i] &= (byte)((0xFF << (8 - remBits)) & 0xFF);
            }
            else
            {
                bytes[i] = 0;
            }
        }

        family = address.AddressFamily;
        maskedBytes = bytes;
        return true;
    }
}
