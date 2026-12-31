#nullable enable
using System.Security.Cryptography;
using ServiceLib.V2Flux.Security;

namespace ServiceLib.V2Flux;

internal static class ManagedProfileMatcher
{
    internal static bool SameSnapshot(List<ProfileItem> previous, List<ProfileItem> current)
    {
        if (previous.Count != current.Count)
        {
            return false;
        }
        var ids = previous.ToDictionary(p => p.IndexId);
        return current.All(p => ids.TryGetValue(p.IndexId, out var old)
            && p.Address == old.Address && p.Remarks == old.Remarks);
    }

    internal static async Task<Dictionary<ProfileItem, ProfileItem>> MatchAsync(
        List<ProfileItem> previous, Dictionary<ProfileItem, JsonObject> incoming)
    {
        var oldNames = previous.ToLookup(p => p.Remarks);
        var newNames = incoming.Keys.ToLookup(p => p.Remarks);
        var matches = new Dictionary<ProfileItem, ProfileItem>();
        foreach (var group in newNames)
        {
            if (group.Count() == 1 && oldNames[group.Key].Count() == 1)
                matches.Add(group.Single(), oldNames[group.Key].Single());
        }

        // Only a removed name paired with a new one can be a rename.
        var added = incoming.Keys.Where(p => !oldNames.Contains(p.Remarks)).ToList();
        if (added.Count == 0)
        {
            return matches;
        }
        var removed = previous.Where(p => !newNames.Contains(p.Remarks)).ToList();
        if (removed.Count == 0)
        {
            return matches;
        }

        var oldData = new Dictionary<ProfileItem, JsonObject>();
        foreach (var old in removed)
        {
            if (old.ConfigType != EConfigType.Custom || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(old.Address), "D", out var id)
                || old.Address != $"{id:D}.json") continue;
            try
            {
                var text = V2FluxSecretFiles.ReadAllText(Utils.GetConfigPath(old.Address));
                if (JsonNode.Parse(text) is JsonObject json) oldData.Add(old, WithoutName(json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or CryptographicException)
            {
                // A missing or unreadable old file cannot identify a renamed profile.
            }
        }

        var newData = added.ToDictionary(p => p, p => WithoutName(incoming[p]));
        foreach (var (profile, content) in newData)
        {
            var candidates = oldData.Where(pair => JsonNode.DeepEquals(pair.Value, content)).Take(2).ToList();
            if (candidates.Count == 1 && newData.Values.Count(other => JsonNode.DeepEquals(other, content)) == 1)
                matches.Add(profile, candidates[0].Key);
        }
        return matches;
    }

    private static JsonObject WithoutName(JsonObject source)
    {
        var copy = source.DeepClone().AsObject();
        copy.Remove("remarks");
        copy.Remove("remark");
        return copy;
    }
}
