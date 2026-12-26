using System.Net.NetworkInformation;
using ServiceLib.Common;
using ServiceLib.Handler.Builder;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

/// <summary>
/// Watches OS network address changes and hot-switches Xray onto the new
/// physical egress interface when direct Xray egress is active (e.g. Wi-Fi <-> LAN).
/// </summary>
internal sealed class NetworkInterfaceWatcher : IDisposable
{
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(1500);
    private readonly PlanStore _planStore;
    private readonly object _gate = new();
    private Timer? _debounceTimer;
    private bool _subscribed;
    private int _reloadRunning;

    public NetworkInterfaceWatcher(PlanStore planStore)
    {
        _planStore = planStore;
    }

    public void UpdateActiveState()
    {
        var shouldWatch = _planStore.TryGetRunning(out var state)
            && !string.IsNullOrWhiteSpace(state.Plan.DirectInterface);
        lock (_gate)
        {
            if (shouldWatch && !_subscribed)
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
                _subscribed = true;
            }
            else if (!shouldWatch && _subscribed)
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
                _subscribed = false;
                _debounceTimer?.Dispose();
                _debounceTimer = null;
            }
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (!_subscribed)
            {
                return;
            }
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(OnDebounced, null, DebounceDelay, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounced(object? state)
    {
        if (Interlocked.CompareExchange(ref _reloadRunning, 1, 0) != 0)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAndSwitchAsync();
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"NetworkInterfaceWatcher: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _reloadRunning, 0);
            }
        });
    }

    private async Task CheckAndSwitchAsync()
    {
        if (!_planStore.TryGetRunning(out var running))
        {
            UpdateActiveState();
            return;
        }
        var currentInterface = running.Plan.DirectInterface;
        if (string.IsNullOrWhiteSpace(currentInterface))
        {
            UpdateActiveState();
            return;
        }

        var detected = PhysicalInterfaceDetector.DetectDefaultInterface(V2FluxConstants.TunDeviceName);
        if (string.IsNullOrWhiteSpace(detected)
            || string.Equals(detected, currentInterface, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var config = ConfigTextHandler.Config;
        if (config.TunModeItem?.EnableTun != true || !(config.V2FluxItem?.DirectXrayEgress ?? true))
        {
            return;
        }

        var profileId = running.ProfileId;
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return;
        }
        var profile = await ConfigDbQuery.GetProfileItem(profileId);
        if (profile is null)
        {
            return;
        }

        Logging.SaveLog($"v2Flux network interface changed: '{currentInterface}' -> '{detected}'; hot-switching Xray");
        var allResult = await CoreConfigContextBuilder.BuildAll(config, profile);
        if (!allResult.Success)
        {
            if (allResult.PreSocksResult?.Context.Node is { } preNode)
            {
                _planStore.DiscardCandidate(preNode.IndexId, preNode.Port);
            }
            return;
        }
        await CoreManager.Instance.LoadCore(
            allResult.MainResult.Context,
            allResult.PreSocksResult?.Context,
            allowHotSwitch: true,
            showHotSwitchError: false,
            requestedProfileId: profileId);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_subscribed)
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
                _subscribed = false;
            }
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }
}
