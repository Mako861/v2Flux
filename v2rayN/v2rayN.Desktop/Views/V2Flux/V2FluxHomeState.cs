#nullable enable
using ReactiveUI;

namespace v2rayN.Desktop.Views.V2Flux;

internal sealed class V2FluxHomeState(Func<Action<Config>, Task<int>> save) : ReactiveObject
{
    private DateTimeOffset? _connectedSince;
    private bool _mihomoTrafficActive;

    internal DateTimeOffset? ConnectedSince
    {
        get => _connectedSince;
        private set => this.RaiseAndSetIfChanged(ref _connectedSince, value);
    }

    internal bool MihomoTrafficActive
    {
        get => _mihomoTrafficActive;
        set => this.RaiseAndSetIfChanged(ref _mihomoTrafficActive, value);
    }
    private bool _tunEnabled;

    internal bool UpdateTun(bool enabled)
    {
        bool started = !_tunEnabled && enabled;
        _tunEnabled = enabled;
        return started;
    }

    internal Task<int> SetMinimalModeAsync(bool enabled) => save(c => c.V2FluxItem.MinimalHomeMode = enabled);
    internal Task<int> SetTrafficHiddenAsync(bool hidden) => save(c => c.V2FluxItem.HideHomeTraffic = hidden);

    internal void UpdateConnection(bool connected, bool running, DateTimeOffset now)
        => ConnectedSince = ResolveConnectedSince(ConnectedSince, connected, running, now);

    internal static DateTimeOffset? ResolveConnectedSince(
        DateTimeOffset? current,
        bool isConnected,
        bool isCoreRunning,
        DateTimeOffset now)
    {
        if (isConnected)
        {
            return current ?? now;
        }
        return isCoreRunning ? current : null;
    }
}
