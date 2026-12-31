#nullable enable
namespace ServiceLib.V2Flux;

internal sealed class SubscriptionRefresh : IDisposable
{
    private static readonly Dictionary<string, SubscriptionRefresh> Running = new(StringComparer.Ordinal);
    private readonly string _id;

    private SubscriptionRefresh(string id) => _id = id;

    // A caller can already own the mutation gate. Waiting here could deadlock the importer.
    internal static SubscriptionRefresh? TryBegin(string id)
    {
        lock (Running)
        {
            var refresh = new SubscriptionRefresh(id);
            return Running.TryAdd(id, refresh) ? refresh : null;
        }
    }

    internal static async Task<int> ImportAsync(SubItem item, string data, CancellationToken token)
    {
        var current = await ConfigDbQuery.GetSubItem(item.Id);
        token.ThrowIfCancellationRequested();
        if (!SubscriptionSnapshot.Matches(item, current))
        {
            Logging.SaveLog($"UpdateSubscription: Subscription {item.Id} changed or was removed during update.");
            return 0;
        }

        return ManagedProfilePolicy.IsManagedSubscription(item)
            ? await ManagedSubscriptionImport.ReplaceAsync(data, item, token)
            : await ConfigDbHandler.AddBatchServers(data, item.Id, true);
    }

    public void Dispose()
    {
        lock (Running)
        {
            if (Running.GetValueOrDefault(_id) == this)
                Running.Remove(_id);
        }
    }
}
