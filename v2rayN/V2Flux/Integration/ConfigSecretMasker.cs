using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace V2Flux.Integration;

/// <summary>
/// Single source of truth for masking credentials (and optionally network
/// identifiers such as non-loopback IPs and domains) across ConfigViewService
/// and ConfigArchiveService.
/// </summary>
internal static class ConfigSecretMasker
{
    private static readonly JsonSerializerOptions ViewJsonOptions = new() { WriteIndented = true };
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(150);

    private static readonly HashSet<string> JsonSecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "pass",
        "secret",
        "privatekey",
        "private-key",
        "publickey",
        "public-key",
        "auth",
        "psk",
        "secretkey",
        "presharedkey",
        "pre-shared-key",
        "shortid",
        "short-id",
        "shortids",
        "short-ids",
        "uuid",
        "user",
        "username",
        "token",
        "apikey",
        "api_key",
        "api-key",
        "authorization",
        "auth-str",
        "obfs-password",
        "secret-key",
        "cookie",
        "seed",
    };

    private static readonly HashSet<string> JsonNetworkKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "address",
        "server",
        "servername",
        "sni",
        "host",
        "endpoint",
        "domain",
        "nameservers",
        "nameserver",
    };

    private static readonly HashSet<string> FileExtensionsToKeep = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".json", ".yaml", ".yml", ".txt", ".log", ".db", ".cs", ".config", ".so", ".dylib",
    };

    private static readonly Regex YamlSecretLine = new(
        """^(?<prefix>[ \t]*(?:-[ \t]+)*(?<quote>["']?)(?:password|secret|secretkey|private-key|privatekey|public-key|publickey|pre-shared-key|presharedkey|username|user|pass|uuid|auth|auth-str|obfs-password|psk|short-id|short-ids|shortids|shortid|token)\k<quote>[ \t]*:)(?=[ \t]|\r?$)""" +
        """(?<spacing>[ \t]*)(?<value>"(?:\\[^\r\n]|[^"\\\r\n])*"|'(?:''|[^'\r\n])*'|[^\r\n]*?)""" +
        """(?<suffix>[ \t]*(?:[ \t]#[^\r\n]*)?)(?=\r?$)""",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex YamlNetworkLine = new(
        """^(?<prefix>[ \t]*(?:-[ \t]+)*(?<quote>["']?)(?:server|servername|sni|host|endpoint|address)\k<quote>[ \t]*:)(?=[ \t]|\r?$)""" +
        """(?<spacing>[ \t]*)(?<value>"(?:\\[^\r\n]|[^"\\\r\n])*"|'(?:''|[^'\r\n])*'|[^\r\n]*?)""" +
        """(?<suffix>[ \t]*(?:[ \t]#[^\r\n]*)?)(?=\r?$)""",
        RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex IpTokenRegex = new(
        @"(?<![\w.:%-])(?:\[[0-9a-f:.]+(?:%[0-9a-z_.~-]+)?\](?::[0-9]{1,5})?|[0-9]{1,3}(?:\.[0-9]{1,3}){3}(?::[0-9]{1,5})?|[0-9a-f:]*:[0-9a-f:]+)(?![\w.:%-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    private static readonly Regex DomainTokenRegex = new(
        @"(?<![\w.-])(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})(?![\w.-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        RegexTimeout);

    internal static string MaskYaml(string content, bool maskNetworkIdentifiers)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }
        // First apply layout- and comment-preserving line masking so #region markers,
        // quotes, and indentation stay intact for ConfigViewService and archive diffs.
        var lineMasked = MaskYamlRegexFallback(content, maskNetworkIdentifiers);
        // Verify with YamlDotNet AST that regex masking kept valid YAML and left no
        // unmasked multiline block scalars (|, >), headers, or flow mappings ({...}).
        if (NeedsYamlAstFallback(content, lineMasked, maskNetworkIdentifiers)
            && TryMaskYamlAst(content, maskNetworkIdentifiers, out var astMasked))
        {
            return astMasked;
        }
        return lineMasked;
    }

    private static bool NeedsYamlAstFallback(string original, string lineMasked, bool maskNetworkIdentifiers)
    {
        try
        {
            var maskedDoc = new YamlStream();
            using (var reader = new StringReader(lineMasked))
            {
                maskedDoc.Load(reader);
            }
            foreach (var doc in maskedDoc.Documents)
            {
                if (HasUnmaskedYamlNode(doc.RootNode, headersContext: false, maskNetworkIdentifiers))
                {
                    return true;
                }
            }
            return false;
        }
        catch (YamlException)
        {
            // Regex masking corrupted a multiline scalar (e.g. `password: |` -> `password: '***'`).
            // Use AST masking on the original YAML when the original itself parses cleanly.
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasUnmaskedYamlNode(YamlNode? node, bool headersContext, bool maskNetworkIdentifiers)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var entry in mapping.Children)
                {
                    if (entry.Key is not YamlScalarNode keyNode || keyNode.Value is null)
                    {
                        if (HasUnmaskedYamlNode(entry.Value, headersContext, maskNetworkIdentifiers)) return true;
                        continue;
                    }
                    var key = keyNode.Value;
                    if (headersContext || JsonSecretKeys.Contains(key))
                    {
                        if (HasUnmaskedSecretNode(entry.Value)) return true;
                        continue;
                    }
                    if (maskNetworkIdentifiers && JsonNetworkKeys.Contains(key))
                    {
                        if (HasUnmaskedNetworkNode(entry.Value)) return true;
                        continue;
                    }
                    if (HasUnmaskedYamlNode(entry.Value, headersContext: string.Equals(key, "headers", StringComparison.OrdinalIgnoreCase), maskNetworkIdentifiers))
                    {
                        return true;
                    }
                }
                return false;
            case YamlSequenceNode sequence:
                return sequence.Children.Any(c => HasUnmaskedYamlNode(c, headersContext, maskNetworkIdentifiers));
            default:
                return false;
        }
    }

    private static bool HasUnmaskedSecretNode(YamlNode value) => value switch
    {
        YamlScalarNode s => !string.IsNullOrEmpty(s.Value) && !string.Equals(s.Value, "***", StringComparison.Ordinal),
        YamlSequenceNode seq => seq.Children.Any(HasUnmaskedSecretNode),
        YamlMappingNode map => map.Children.Values.Any(HasUnmaskedSecretNode),
        _ => false,
    };

    private static bool HasUnmaskedNetworkNode(YamlNode value) => value switch
    {
        YamlScalarNode s => !string.IsNullOrEmpty(s.Value)
            && !string.Equals(MaskNetworkIdentifiersInText(s.Value), s.Value, StringComparison.Ordinal),
        YamlSequenceNode seq => seq.Children.Any(HasUnmaskedNetworkNode),
        YamlMappingNode map => map.Children.Values.Any(HasUnmaskedNetworkNode),
        _ => false,
    };

    private static bool TryMaskYamlAst(string content, bool maskNetworkIdentifiers, out string masked)
    {
        masked = string.Empty;
        try
        {
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal);
            var lines = normalized.Split('\n');
            var headerCount = 0;
            while (headerCount < lines.Length && lines[headerCount].TrimStart().StartsWith('#'))
            {
                headerCount++;
            }
            var header = headerCount > 0 ? string.Join(newline, lines[..headerCount]) + newline : string.Empty;
            var body = headerCount > 0 ? string.Join('\n', lines[headerCount..]) : normalized;
            if (string.IsNullOrWhiteSpace(body))
            {
                masked = content;
                return true;
            }

            var yaml = new YamlStream();
            using (var reader = new StringReader(body))
            {
                yaml.Load(reader);
            }
            if (yaml.Documents.Count == 0)
            {
                return false;
            }
            foreach (var doc in yaml.Documents)
            {
                MaskYamlNode(doc.RootNode, headersContext: false, maskNetworkIdentifiers);
            }
            using var writer = new StringWriter { NewLine = newline };
            yaml.Save(writer, assignAnchors: false);
            masked = header + writer.ToString();
            return true;
        }
        catch (Exception ex) when (ex is YamlException or ArgumentException or InvalidOperationException or RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static void MaskYamlNode(YamlNode? node, bool headersContext, bool maskNetworkIdentifiers)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var entry in mapping.Children.ToList())
                {
                    if (entry.Key is not YamlScalarNode keyNode || keyNode.Value is null)
                    {
                        MaskYamlNode(entry.Value, headersContext, maskNetworkIdentifiers);
                        continue;
                    }
                    var key = keyNode.Value;
                    if (headersContext || JsonSecretKeys.Contains(key))
                    {
                        mapping.Children[keyNode] = MaskYamlSecretValue(entry.Value);
                        continue;
                    }
                    if (maskNetworkIdentifiers && JsonNetworkKeys.Contains(key))
                    {
                        mapping.Children[keyNode] = MaskYamlNetworkValue(entry.Value);
                        continue;
                    }
                    MaskYamlNode(entry.Value, headersContext: string.Equals(key, "headers", StringComparison.OrdinalIgnoreCase), maskNetworkIdentifiers);
                }
                break;
            case YamlSequenceNode sequence:
                for (var i = 0; i < sequence.Children.Count; i++)
                {
                    var child = sequence.Children[i];
                    if (child is YamlScalarNode scalar)
                    {
                        if (headersContext && !string.IsNullOrEmpty(scalar.Value))
                        {
                            sequence.Children[i] = new YamlScalarNode("***");
                        }
                        else if (maskNetworkIdentifiers && !string.IsNullOrEmpty(scalar.Value))
                        {
                            scalar.Value = MaskNetworkIdentifiersInText(scalar.Value);
                        }
                    }
                    else
                    {
                        MaskYamlNode(child, headersContext, maskNetworkIdentifiers);
                    }
                }
                break;
            case YamlScalarNode rootScalar when maskNetworkIdentifiers && !string.IsNullOrEmpty(rootScalar.Value):
                rootScalar.Value = MaskNetworkIdentifiersInText(rootScalar.Value);
                break;
        }
    }

    private static YamlNode MaskYamlSecretValue(YamlNode value) => value switch
    {
        YamlScalarNode => new YamlScalarNode("***"),
        YamlSequenceNode seq => new YamlSequenceNode(seq.Children.Select(MaskYamlSecretValue)),
        YamlMappingNode map => new YamlMappingNode(map.Children.Select(kv => new KeyValuePair<YamlNode, YamlNode>(kv.Key, MaskYamlSecretValue(kv.Value)))),
        _ => new YamlScalarNode("***"),
    };

    private static YamlNode MaskYamlNetworkValue(YamlNode value) => value switch
    {
        YamlScalarNode s when !string.IsNullOrEmpty(s.Value) => new YamlScalarNode(MaskNetworkIdentifiersInText(s.Value)),
        YamlScalarNode s => s,
        YamlSequenceNode seq => new YamlSequenceNode(seq.Children.Select(MaskYamlNetworkValue)),
        YamlMappingNode map => new YamlMappingNode(map.Children.Select(kv => new KeyValuePair<YamlNode, YamlNode>(kv.Key, MaskYamlNetworkValue(kv.Value)))),
        _ => new YamlScalarNode("***"),
    };

    private static string MaskYamlRegexFallback(string content, bool maskNetworkIdentifiers)
    {
        try
        {
            var result = YamlSecretLine.Replace(content, match => ReplaceYamlValue(match, preserveLoopback: false));
            if (!maskNetworkIdentifiers)
            {
                return result;
            }
            result = YamlNetworkLine.Replace(result, match => ReplaceYamlValue(match, preserveLoopback: true));
            var newline = result.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = result.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }
                lines[i] = MaskNetworkIdentifiersInText(line);
            }
            return string.Join(newline, lines);
        }
        catch (RegexMatchTimeoutException)
        {
            return "# '***'\n";
        }
    }

    internal static string? MaskJsonForView(string raw)
    {
        try
        {
            var node = JsonNode.Parse(raw);
            if (node is null)
            {
                return null;
            }
            MaskJsonNode(node, keyContext: false, idContext: false, headersContext: false, maskNetworkIdentifiers: false);
            return node.ToJsonString(ViewJsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static string MaskJsonForArchive(string raw)
    {
        try
        {
            using var json = JsonDocument.Parse(raw);
            if (json.RootElement.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                using var buffer = new MemoryStream();
                using var writer = new Utf8JsonWriter(buffer);
                WriteArchiveJson(writer, json.RootElement, keyContext: false, idContext: false, mask: false, headersContext: false, networkContext: false);
                writer.Flush();
                return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or RegexMatchTimeoutException)
        {
            // Invalid syntax or Unicode cannot be safely walked. Never archive raw text.
        }
        return "{\"archive\":\"***\"}";
    }

    private static void MaskJsonNode(JsonNode? node, bool keyContext, bool idContext, bool headersContext, bool maskNetworkIdentifiers)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj.ToList())
                {
                    var name = pair.Key.ToLowerInvariant();
                    if (headersContext)
                    {
                        obj[pair.Key] = MaskJsonNodeValue(pair.Value);
                        continue;
                    }
                    var isSecret = IsSecretJsonKey(name, keyContext, idContext);
                    if (isSecret)
                    {
                        obj[pair.Key] = MaskJsonNodeValue(pair.Value);
                        continue;
                    }
                    if (maskNetworkIdentifiers && JsonNetworkKeys.Contains(name))
                    {
                        obj[pair.Key] = MaskJsonNetworkNodeValue(pair.Value);
                        continue;
                    }
                    MaskJsonNode(
                        pair.Value,
                        keyContext || name is "settings" or "users" or "ss" or "wireguard" or "certificates",
                        idContext || name is "settings" or "users" or "vnext" or "clients",
                        headersContext: name == "headers",
                        maskNetworkIdentifiers);
                }
                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    MaskJsonNode(item, keyContext, idContext, headersContext, maskNetworkIdentifiers);
                }
                break;
        }
    }

    private static JsonNode MaskJsonNodeValue(JsonNode? value)
    {
        if (value is JsonArray array)
        {
            var masked = new JsonArray();
            foreach (var item in array)
            {
                masked.Add(item is JsonValue ? "***" : MaskJsonNodeValue(item));
            }
            return masked;
        }
        return JsonValue.Create("***")!;
    }

    private static JsonNode? MaskJsonNetworkNodeValue(JsonNode? value)
    {
        if (value is JsonArray array)
        {
            var masked = new JsonArray();
            foreach (var item in array)
            {
                masked.Add(MaskJsonNetworkNodeValue(item));
            }
            return masked;
        }
        if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text))
        {
            return IsLoopbackValue(text) ? text : JsonValue.Create("***");
        }
        return value;
    }

    private static void WriteArchiveJson(
        Utf8JsonWriter writer,
        JsonElement element,
        bool keyContext,
        bool idContext,
        bool mask,
        bool headersContext,
        bool networkContext)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject())
                {
                    var name = property.Name.ToLowerInvariant();
                    var isSecret = IsSecretJsonKey(name, keyContext, idContext);
                    var isNetwork = JsonNetworkKeys.Contains(name);
                    var headerContext = name == "headers";
                    writer.WritePropertyName(property.Name);
                    WriteArchiveJson(
                        writer,
                        property.Value,
                        keyContext || name is "settings" or "users" or "ss" or "wireguard" or "certificates",
                        idContext || name is "settings" or "users" or "vnext" or "clients",
                        mask || isSecret || headerContext || headersContext,
                        headersContext || headerContext,
                        networkContext || isNetwork);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    WriteArchiveJson(writer, item, keyContext, idContext, mask, headersContext, networkContext);
                }
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                if (mask)
                {
                    writer.WriteStringValue("***");
                    break;
                }
                var text = element.GetString() ?? string.Empty;
                if (networkContext)
                {
                    writer.WriteStringValue(IsLoopbackValue(text) ? text : "***");
                    break;
                }
                writer.WriteStringValue(MaskNetworkIdentifiersInText(text));
                break;
            default:
                if (mask && element.ValueKind != JsonValueKind.Null)
                {
                    writer.WriteStringValue("***");
                }
                else
                {
                    element.WriteTo(writer);
                }
                break;
        }
    }

    private static bool IsSecretJsonKey(string lowerName, bool keyContext, bool idContext)
        => JsonSecretKeys.Contains(lowerName)
            || (keyContext && lowerName == "key")
            || (idContext && lowerName == "id");

    private static string ReplaceYamlValue(Match match, bool preserveLoopback)
    {
        var rawValue = match.Groups["value"].Value;
        if (preserveLoopback)
        {
            var unquoted = UnquoteYamlScalar(rawValue);
            if (IsLoopbackValue(unquoted))
            {
                return match.Value;
            }
        }
        var spacing = match.Groups["spacing"].Length == 0 ? " " : match.Groups["spacing"].Value;
        var replacement = rawValue.StartsWith('"') ? "\"***\"" : "'***'";
        return match.Groups["prefix"].Value + spacing + replacement + match.Groups["suffix"].Value;
    }

    private static string UnquoteYamlScalar(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && ((trimmed[0] == '\'' && trimmed[^1] == '\'') || (trimmed[0] == '"' && trimmed[^1] == '"')))
        {
            return trimmed[1..^1].Trim();
        }
        return trimmed;
    }

    private static string MaskNetworkIdentifiersInText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }
        var result = IpTokenRegex.Replace(text, match =>
        {
            var token = match.Value;
            if (IsLoopbackValue(token))
            {
                return token;
            }
            return IsValidIpToken(token) ? "<ip>" : token;
        });
        result = DomainTokenRegex.Replace(result, match =>
        {
            var token = match.Value;
            if (token.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || token.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            {
                return token;
            }
            var ext = Path.GetExtension(token);
            if (!string.IsNullOrEmpty(ext) && FileExtensionsToKeep.Contains(ext))
            {
                return token;
            }
            return "<domain>";
        });
        return result;
    }

    private static bool IsLoopbackValue(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var bare = trimmed;
        if (bare.StartsWith('[') && bare.IndexOf(']') is > 0 and var close)
        {
            bare = bare[1..close];
        }
        else
        {
            var colon = bare.LastIndexOf(':');
            if (colon > 0 && bare.IndexOf(':') == colon && bare[(colon + 1)..].All(char.IsAsciiDigit))
            {
                bare = bare[..colon];
            }
        }
        var slash = bare.IndexOf('/');
        if (slash > 0)
        {
            bare = bare[..slash];
        }
        if (IPAddress.TryParse(bare, out var address))
        {
            return IPAddress.IsLoopback(address);
        }
        return false;
    }

    private static bool IsValidIpToken(string token)
    {
        var bare = token;
        if (bare.StartsWith('[') && bare.IndexOf(']') is > 0 and var close)
        {
            var suffix = bare[(close + 1)..];
            if (suffix.Length > 0 && !IsValidPortSuffix(suffix))
            {
                return false;
            }
            bare = bare[1..close];
        }
        else
        {
            var colon = bare.LastIndexOf(':');
            if (colon > 0 && bare.IndexOf(':') == colon && IsValidPortSuffix(bare[colon..]))
            {
                bare = bare[..colon];
            }
        }
        var zone = bare.IndexOf('%');
        if (zone > 0)
        {
            bare = bare[..zone];
        }
        if (bare.Contains(':'))
        {
            return IPAddress.TryParse(bare, out var ipv6) && ipv6.AddressFamily == AddressFamily.InterNetworkV6;
        }
        return bare.Count(c => c == '.') == 3
            && IPAddress.TryParse(bare, out var ipv4)
            && ipv4.AddressFamily == AddressFamily.InterNetwork;
    }

    private static bool IsValidPortSuffix(string suffix)
        => suffix.Length is >= 2 and <= 6
            && suffix[0] == ':'
            && int.TryParse(suffix.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port)
            && port is >= 0 and <= 65535;
}
