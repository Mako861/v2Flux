using System.Text.Json.Nodes;

namespace V2Flux.Core;

/// <summary>Reads Xray routing without relying on ambiguous case-insensitive JSON aliases.</summary>
internal sealed record RoutingInput(JsonArray Rules, string? DomainStrategy, bool ScriptPresent, bool BalancersPresent, string? ShapeError)
{
    public static RoutingInput Read(JsonObject source)
    {
        if (!JsonSupport.TryGetUniquePropertyIgnoreCase(source, "routing", out var node))
        {
            return Invalid("routing: duplicate case-insensitive property; routing conversion is incomplete.");
        }
        if (node is null)
        {
            return new(new JsonArray(), null, false, false, null);
        }
        if (node is not JsonObject routing)
        {
            return Invalid("routing: expected an object; routing conversion is incomplete.");
        }
        if (!JsonSupport.TryGetUniquePropertyIgnoreCase(routing, "rules", out var rules)
            || !JsonSupport.TryGetUniquePropertyIgnoreCase(routing, "domainStrategy", out var strategy)
            || !JsonSupport.TryGetUniquePropertyIgnoreCase(routing, "script", out var script)
            || !JsonSupport.TryGetUniquePropertyIgnoreCase(routing, "balancers", out var balancers))
            return Invalid("routing: duplicate case-insensitive property; routing conversion is incomplete.");
        if (rules is not null and not JsonArray)
        {
            return Invalid("routing.rules: expected an array; routing conversion is incomplete.");
        }
        if (strategy is not null && JsonSupport.StrictString(strategy) is null)
        {
            return Invalid("routing.domainStrategy: expected a string; routing conversion is incomplete.");
        }
        if (balancers is not null and not JsonArray)
        {
            return Invalid("routing.balancers: expected an array; routing conversion is incomplete.");
        }
        var hasScript = script switch
        {
            null => false,
            JsonValue value when value.TryGetValue<string>(out var code) => !string.IsNullOrWhiteSpace(code),
            JsonObject obj => obj.Count > 0,
            JsonArray array => array.Count > 0,
            _ => true,
        };
        return new(rules as JsonArray ?? new JsonArray(), JsonSupport.StrictString(strategy), hasScript,
            balancers is JsonArray { Count: > 0 }, null);
    }

    // Returns null when the source inbound list is present but malformed: the
    // converter then treats non-bridge inboundTag rules as fail-safe (unknown
    // topology) instead of assuming they are dead.
    public static IReadOnlyCollection<string>? ReadSourceInboundTags(JsonObject source)
    {
        if (!JsonSupport.TryGetUniquePropertyIgnoreCase(source, "inbounds", out var inboundsNode))
        {
            return null;
        }
        if (inboundsNode is null)
        {
            return [];
        }
        if (inboundsNode is not JsonArray inbounds)
        {
            return null;
        }
        var tags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in inbounds)
        {
            if (entry is not JsonObject inbound || !JsonSupport.TryGetUniquePropertyIgnoreCase(inbound, "tag", out var tagNode))
            {
                return null;
            }
            if (tagNode is null)
            {
                continue;
            }
            var tag = JsonSupport.StrictString(tagNode);
            if (string.IsNullOrWhiteSpace(tag) || tag.Any(char.IsControl))
            {
                return null;
            }
            tags.Add(tag);
        }
        return tags;
    }

    private static RoutingInput Invalid(string reason) => new(new JsonArray(), null, false, false, reason);
}
