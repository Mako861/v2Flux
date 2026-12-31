#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>
/// Selects every Mihomo connection that belongs to the same process as the selected one.
/// Matches by full process path when it is known, otherwise by process name.
/// </summary>
public static class ConnectionProcessMatcher
{
    public static string ProcessName(MetadataItem? meta)
    {
        if (meta is null)
        {
            return string.Empty;
        }
        if (!string.IsNullOrWhiteSpace(meta.process))
        {
            return meta.process;
        }
        var path = meta.processPath ?? string.Empty;
        var index = path.LastIndexOfAny(['\\', '/']);
        return index >= 0 ? path[(index + 1)..] : path;
    }

    public static IReadOnlyList<string> SelectIds(IEnumerable<ConnectionItem>? connections, string? process, string? processPath)
    {
        var byPath = !string.IsNullOrWhiteSpace(processPath);
        var byName = !string.IsNullOrWhiteSpace(process);
        if (connections is null || (!byPath && !byName))
        {
            return [];
        }

        var result = new List<string>();
        foreach (var item in connections)
        {
            if (string.IsNullOrEmpty(item.id) || item.metadata is null)
            {
                continue;
            }
            var match = byPath
                ? string.Equals(item.metadata.processPath, processPath, StringComparison.OrdinalIgnoreCase)
                : string.Equals(ProcessName(item.metadata), process, StringComparison.OrdinalIgnoreCase);
            if (match)
            {
                result.Add(item.id);
            }
        }
        return result;
    }
}
