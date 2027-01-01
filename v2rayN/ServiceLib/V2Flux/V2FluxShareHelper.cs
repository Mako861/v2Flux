#nullable enable
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ServiceLib.Handler.Fmt;

namespace ServiceLib.V2Flux;

/// <summary>
/// Builds shareable URIs for profiles when the stock FmtHandler returns empty
/// (notably v2Flux managed EConfigType.Custom profiles stored as Xray JSON).
/// </summary>
public static class V2FluxShareHelper
{
    private static readonly HashSet<string> SupportedProtocols = new(StringComparer.OrdinalIgnoreCase)
    {
        "vless", "vmess", "trojan", "shadowsocks"
    };

    public static string? TryBuildShareUri(ProfileItem item, string? fallbackSubUrl = null)
    {
        var stock = FmtHandler.GetShareUri(item);
        if (!string.IsNullOrWhiteSpace(stock))
        {
            return stock;
        }

        if (item.ConfigType == EConfigType.Custom && !string.IsNullOrWhiteSpace(item.Address))
        {
            var path = Path.IsPathRooted(item.Address)
                ? item.Address
                : Utils.GetConfigPath(item.Address);
            if (File.Exists(path))
            {
                try
                {
                    var json = ServiceLib.V2Flux.Security.V2FluxSecretFiles.ReadAllText(path);
                    var built = TryBuildShareUriFromJson(json, item.Remarks);
                    if (!string.IsNullOrWhiteSpace(built))
                    {
                        return built;
                    }
                }
                catch
                {
                    // Fall through to subscription URL fallback.
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackSubUrl)
            && (fallbackSubUrl.StartsWith(Global.HttpsProtocol, StringComparison.OrdinalIgnoreCase)
                || fallbackSubUrl.StartsWith(Global.HttpProtocol, StringComparison.OrdinalIgnoreCase)))
        {
            return fallbackSubUrl.Trim();
        }

        return null;
    }

    public static string? TryBuildShareUriFromJson(string json, string? remarks = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch
        {
            return null;
        }

        if (root?["outbounds"] is not JsonArray outbounds)
        {
            return null;
        }

        var proxy = outbounds
            .OfType<JsonObject>()
            .FirstOrDefault(o =>
                GetString(o, "protocol") is string proto
                && SupportedProtocols.Contains(proto));
        if (proxy is null)
        {
            return null;
        }

        var protocol = GetString(proxy, "protocol")!.ToLowerInvariant();
        var settings = proxy["settings"] as JsonObject;
        if (settings is null)
        {
            return null;
        }

        var stream = proxy["streamSettings"] as JsonObject;
        var label = string.IsNullOrWhiteSpace(remarks) ? (GetString(root as JsonObject, "remarks") ?? "v2Flux") : remarks;

        return protocol switch
        {
            "vless" => BuildVlessUri(settings, stream, label),
            "trojan" => BuildTrojanUri(settings, stream, label),
            "shadowsocks" => BuildShadowsocksUri(settings, label),
            "vmess" => BuildVmessUri(settings, stream, label),
            _ => null
        };
    }

    private static string? BuildVlessUri(JsonObject settings, JsonObject? stream, string label)
    {
        var (address, port, userObj) = ExtractEndpointAndUser(settings, "vnext");
        if (string.IsNullOrWhiteSpace(address) || port <= 0)
        {
            return null;
        }

        var id = GetString(userObj, "id") ?? GetString(settings, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var query = new List<string>();
        var encryption = GetString(userObj, "encryption") ?? GetString(settings, "encryption") ?? "none";
        AddQuery(query, "encryption", encryption);

        var flow = GetString(userObj, "flow") ?? GetString(settings, "flow");
        AddQuery(query, "flow", flow);

        AppendStreamQuery(query, stream);
        return $"vless://{Uri.EscapeDataString(id)}@{FormatHost(address)}:{port}?{string.Join('&', query)}#{Uri.EscapeDataString(label)}";
    }

    private static string? BuildTrojanUri(JsonObject settings, JsonObject? stream, string label)
    {
        var (address, port, serverObj) = ExtractEndpointAndUser(settings, "servers");
        if (string.IsNullOrWhiteSpace(address) || port <= 0)
        {
            return null;
        }

        var password = GetString(serverObj, "password") ?? GetString(settings, "password");
        if (string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        var query = new List<string>();
        AppendStreamQuery(query, stream);
        var qs = query.Count > 0 ? $"?{string.Join('&', query)}" : string.Empty;
        return $"trojan://{Uri.EscapeDataString(password)}@{FormatHost(address)}:{port}{qs}#{Uri.EscapeDataString(label)}";
    }

    private static string? BuildShadowsocksUri(JsonObject settings, string label)
    {
        var (address, port, serverObj) = ExtractEndpointAndUser(settings, "servers");
        if (string.IsNullOrWhiteSpace(address) || port <= 0)
        {
            return null;
        }

        var method = GetString(serverObj, "method") ?? GetString(settings, "method");
        var password = GetString(serverObj, "password") ?? GetString(settings, "password");
        if (string.IsNullOrWhiteSpace(method) || string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        var userInfo = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{method}:{password}")).TrimEnd('=');
        return $"ss://{userInfo}@{FormatHost(address)}:{port}#{Uri.EscapeDataString(label)}";
    }

    private static string? BuildVmessUri(JsonObject settings, JsonObject? stream, string label)
    {
        var (address, port, userObj) = ExtractEndpointAndUser(settings, "vnext");
        if (string.IsNullOrWhiteSpace(address) || port <= 0)
        {
            return null;
        }

        var id = GetString(userObj, "id") ?? GetString(settings, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var aid = GetInt(userObj, "alterId") ?? GetInt(settings, "alterId") ?? 0;
        var net = GetString(stream, "network") ?? "tcp";
        var security = GetString(stream, "security") ?? string.Empty;
        var tlsObj = stream?["tlsSettings"] as JsonObject;
        var wsObj = stream?["wsSettings"] as JsonObject;
        var grpcObj = stream?["grpcSettings"] as JsonObject;
        var sni = GetString(tlsObj, "serverName") ?? string.Empty;
        var host = GetString(wsObj, "host")
            ?? GetString(wsObj?["headers"] as JsonObject, "Host")
            ?? GetString(grpcObj, "authority")
            ?? string.Empty;
        var path = GetString(wsObj, "path")
            ?? GetString(grpcObj, "serviceName")
            ?? string.Empty;

        var payload = new JsonObject
        {
            ["v"] = "2",
            ["ps"] = label,
            ["add"] = address,
            ["port"] = port.ToString(),
            ["id"] = id,
            ["aid"] = aid.ToString(),
            ["scy"] = GetString(userObj, "security") ?? GetString(settings, "security") ?? "auto",
            ["net"] = net,
            ["type"] = "none",
            ["host"] = host,
            ["path"] = path,
            ["tls"] = string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase) ? "tls" : string.Empty,
            ["sni"] = sni
        };

        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToJsonString()));
        return $"vmess://{encoded}";
    }

    private static (string? Address, int Port, JsonObject? NestedObj) ExtractEndpointAndUser(JsonObject settings, string legacyArrayName)
    {
        // Xray 26.12+ flat format.
        var flatAddr = GetString(settings, "address");
        var flatPort = GetInt(settings, "port") ?? 0;
        if (!string.IsNullOrWhiteSpace(flatAddr) && flatPort > 0)
        {
            return (flatAddr, flatPort, null);
        }

        // Legacy vnext / servers array format.
        if (settings[legacyArrayName] is JsonArray arr && arr.Count > 0 && arr[0] is JsonObject entry)
        {
            var addr = GetString(entry, "address");
            var port = GetInt(entry, "port") ?? 0;
            var user = entry["users"] is JsonArray users && users.Count > 0 && users[0] is JsonObject u
                ? u
                : entry;
            return (addr, port, user);
        }

        return (null, 0, null);
    }

    private static void AppendStreamQuery(List<string> query, JsonObject? stream)
    {
        if (stream is null)
        {
            return;
        }

        var network = GetString(stream, "network") ?? "tcp";
        AddQuery(query, "type", network);

        var security = GetString(stream, "security");
        AddQuery(query, "security", security);

        if (string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase)
            && stream["realitySettings"] is JsonObject reality)
        {
            AddQuery(query, "sni", GetString(reality, "serverName"));
            AddQuery(query, "fp", GetString(reality, "fingerprint"));
            AddQuery(query, "pbk", GetString(reality, "publicKey"));
            AddQuery(query, "sid", GetString(reality, "shortId"));
            AddQuery(query, "spx", GetString(reality, "spiderX"));
        }
        else if (string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase)
            && stream["tlsSettings"] is JsonObject tls)
        {
            AddQuery(query, "sni", GetString(tls, "serverName"));
            AddQuery(query, "fp", GetString(tls, "fingerprint"));
            if (tls["alpn"] is JsonArray alpn && alpn.Count > 0)
            {
                var values = alpn
                    .Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x));
                AddQuery(query, "alpn", string.Join(',', values));
            }
        }

        if (stream["wsSettings"] is JsonObject ws)
        {
            AddQuery(query, "path", GetString(ws, "path"));
            AddQuery(query, "host", GetString(ws, "host") ?? GetString(ws["headers"] as JsonObject, "Host"));
        }
        else if (stream["grpcSettings"] is JsonObject grpc)
        {
            AddQuery(query, "serviceName", GetString(grpc, "serviceName"));
            AddQuery(query, "authority", GetString(grpc, "authority"));
            if (GetBool(grpc, "multiMode") == true)
            {
                AddQuery(query, "mode", "multi");
            }
        }
        else if ((stream["xhttpSettings"] ?? stream["splithttpSettings"]) is JsonObject xhttp)
        {
            AddQuery(query, "path", GetString(xhttp, "path"));
            AddQuery(query, "host", GetString(xhttp, "host"));
            AddQuery(query, "mode", GetString(xhttp, "mode"));
        }
        else if (stream["httpupgradeSettings"] is JsonObject httpUpgrade)
        {
            AddQuery(query, "path", GetString(httpUpgrade, "path"));
            AddQuery(query, "host", GetString(httpUpgrade, "host"));
        }
    }

    private static void AddQuery(List<string> query, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            query.Add($"{key}={Uri.EscapeDataString(value)}");
        }
    }

    private static string FormatHost(string host)
        => host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

    private static string? GetString(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        return node is JsonValue val && val.TryGetValue<string>(out var s) ? s : null;
    }

    private static bool? GetBool(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        return node is JsonValue val && val.TryGetValue<bool>(out var b) ? b : null;
    }

    private static int? GetInt(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
        {
            return null;
        }
        if (node is JsonValue val)
        {
            if (val.TryGetValue<int>(out var i))
            {
                return i;
            }
            if (val.TryGetValue<string>(out var s) && int.TryParse(s, out var parsed))
            {
                return parsed;
            }
        }
        return null;
    }
}
