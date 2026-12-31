using System.Security.Cryptography;
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace V2Flux.Core;

internal static class JsonSupport
{
    public static string Hash(JsonNode node)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonical(writer, node);
        }
        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var (name, value) in obj.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(name);
                    WriteCanonical(writer, value);
                }
                writer.WriteEndObject();
                break;
            case JsonArray array:
                writer.WriteStartArray();
                foreach (var item in array) WriteCanonical(writer, item);
                writer.WriteEndArray();
                break;
            case null:
                writer.WriteNullValue();
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    public static string? String(JsonNode? node) => node is null ? null : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToString();

    public static string? StrictString(JsonNode? node) => node is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    /// <summary>Reject differently cased aliases whose effective JSON value could be ambiguous.</summary>
    public static bool TryGetUniquePropertyIgnoreCase(JsonObject? obj, string name, out JsonNode? value)
    {
        value = null;
        if (obj is null)
        {
            return true;
        }
        var found = false;
        foreach (var pair in obj)
        {
            if (!pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (found)
            {
                return false;
            }
            value = pair.Value;
            found = true;
        }
        return true;
    }

    public static IEnumerable<string> Strings(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            foreach (var value in array)
            {
                var text = String(value);
                if (!string.IsNullOrWhiteSpace(text)) yield return text;
            }
        }
        else
        {
            var text = String(node);
            if (!string.IsNullOrWhiteSpace(text)) yield return text;
        }
    }
}
