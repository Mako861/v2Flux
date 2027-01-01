#nullable enable
using System.Text.Json.Nodes;

namespace ServiceLib.V2Flux;

/// <summary>
/// Shared Xray JSON outbound helpers used across ServiceLib and V2Flux
/// (avoids duplicated legacy flattening and host extraction logic).
/// </summary>
public static class XrayOutboundJsonHelper
{
    public static bool FlattenLegacyOutbound(
        JsonObject outbound,
        Action<string>? onConverted = null,
        Action<string>? onWarning = null)
    {
        var protocol = TryReadStrictString(outbound["protocol"])?.ToLowerInvariant();
        if (outbound["settings"] is not JsonObject settings)
        {
            return false;
        }

        string? arrayKey = null;
        JsonObject? entry = null;
        if (protocol is "vless" or "vmess"
            && settings["vnext"] is JsonArray vnext
            && vnext.Count > 0
            && vnext[0] is JsonObject v0)
        {
            arrayKey = "vnext";
            entry = v0;
        }
        else if (protocol is "trojan" or "shadowsocks" or "socks" or "http"
            && settings["servers"] is JsonArray servers
            && servers.Count > 0
            && servers[0] is JsonObject s0)
        {
            arrayKey = "servers";
            entry = s0;
        }

        if (arrayKey is null || entry is null)
        {
            return false;
        }

        if (settings[arrayKey] is JsonArray { Count: > 1 } alternatives)
        {
            onWarning?.Invoke($"Legacy settings.{arrayKey}: kept first entry, omitted {alternatives.Count - 1} additional entries.");
        }
        if (entry["users"] is JsonArray { Count: > 1 } accounts)
        {
            onWarning?.Invoke($"Legacy settings.{arrayKey}[0].users: kept first user, omitted {accounts.Count - 1} additional users.");
        }

        var flat = new JsonObject();
        foreach (var (k, v) in settings)
        {
            if (!k.Equals(arrayKey, StringComparison.OrdinalIgnoreCase))
            {
                flat[k] = v?.DeepClone();
            }
        }
        foreach (var (k, v) in entry)
        {
            if (!k.Equals("users", StringComparison.OrdinalIgnoreCase))
            {
                flat[k] = v?.DeepClone();
            }
        }
        if (entry["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u0)
        {
            foreach (var (k, v) in u0)
            {
                flat[k] = v?.DeepClone();
            }
        }

        outbound["settings"] = flat;
        onConverted?.Invoke($"Migrated legacy '{protocol}' settings.{arrayKey} to flat settings for Xray 26.12+ compatibility.");
        return true;
    }

    public static List<string> CollectOutboundHosts(JsonObject source)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source["outbounds"] is not JsonArray outbounds)
        {
            return [];
        }

        foreach (var outbound in outbounds.OfType<JsonObject>())
        {
            var tag = TryReadStrictString(outbound["tag"]);
            var protocol = TryReadStrictString(outbound["protocol"]);
            if (string.Equals(tag, "v2fl-protect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "freedom", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "blackhole", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "dns", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "loopback", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddHostString(outbound["settings"]?["address"], result);
            foreach (var key in new[] { "servers", "vnext" })
            {
                if (outbound["settings"]?[key] is JsonArray servers)
                {
                    foreach (var server in servers.OfType<JsonObject>())
                    {
                        AddHostString(server["address"], result);
                    }
                }
            }
            if (outbound["settings"]?["peers"] is JsonArray peers)
            {
                foreach (var peer in peers.OfType<JsonObject>())
                {
                    if (TryReadStrictString(peer["endpoint"]) is { } text
                        && Uri.TryCreate("udp://" + text, UriKind.Absolute, out var uri)
                        && uri.Port > 0)
                    {
                        result.Add(uri.IdnHost);
                    }
                }
            }
        }

        return result.ToList();
    }

    private static void AddHostString(JsonNode? node, HashSet<string> result)
    {
        if (TryReadStrictString(node) is { } text && !string.IsNullOrWhiteSpace(text))
        {
            result.Add(text.Trim());
        }
    }

    private static string? TryReadStrictString(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var s) ? s : null;
}
