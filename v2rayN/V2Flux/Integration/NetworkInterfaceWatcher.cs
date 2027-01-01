using System.Net.NetworkInformation;
using ServiceLib.Common;
using ServiceLib.Handler.Builder;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

/// <summary>
/// Watches OS network address changes and hot-switches Xray onto the new
/// physical egress interface when direct Xray egress is active (e.g. Wi-Fi <-> LAN).
/// </summary>
internal sealed class NetworkInterfaceWatcher : IDisposable
{
    private static readonly TimeSpan DefaultDebounceDelay = TimeSpan.FromMilliseconds(1500);
    private readonly PlanStore _planStore;
    private readonly Func<string?> _detectInterface;
    private readonly Func<long> _getGeneration;
    private readonly Func<string, Task<ProfileItem?>> _getProfile;
    private readonly Func<ProfileItem, long, Task> _buildAndLoad;
    private readonly Func<bool> _isTransitioning;
    private readonly Func<string?> _getSelectedProfileId;
    private readonly TimeSpan _debounceDelay;
    private readonly object _gate = new();
    private Timer? _debounceTimer;
    private bool _subscribed;
    private bool _disposed;
    private bool _pendingRecheck;
    private int _reloadRunning;

    internal bool IsSubscribed
    {
        get
        {
            lock (_gate) return _subscribed;
        }
    }

    public NetworkInterfaceWatcher(PlanStore planStore)
        : this(
            planStore,
            () => PhysicalInterfaceDetector.DetectDefaultInterface(V2FluxConstants.TunDeviceName),
            () => CoreManager.Instance.LoadGeneration,
            ConfigDbQuery.GetProfileItem,
            (profile, expectedGeneration) => BuildAndLoadAsync(planStore, profile, expectedGeneration),
            DefaultDebounceDelay)
    {
    }

    internal NetworkInterfaceWatcher(
        PlanStore planStore,
        Func<string?> detectInterface,
        Func<long> getGeneration,
        Func<string, Task<ProfileItem?>> getProfile,
        Func<ProfileItem, long, Task> buildAndLoad,
        TimeSpan debounceDelay,
        Func<bool>? isTransitioning = null,
        Func<string?>? getSelectedProfileId = null)
    {
        _planStore = planStore;
        _detectInterface = detectInterface;
        _getGeneration = getGeneration;
        _getProfile = getProfile;
        _buildAndLoad = buildAndLoad;
        _debounceDelay = debounceDelay;
        _isTransitioning = isTransitioning ?? new Func<bool>(() => CoreManager.Instance.IsTransitioning);
        _getSelectedProfileId = getSelectedProfileId ?? new Func<string?>(() => ConfigTextHandler.Config.IndexId);
    }

    public void UpdateActiveState()
    {
        var shouldWatch = _planStore.TryGetRunning(out var state)
            && !string.IsNullOrWhiteSpace(state.Plan.DirectInterface);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            if (shouldWatch && !_subscribed)
            {
                NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
                _subscribed = true;
            }
            else if (!shouldWatch && _subscribed)
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
                _subscribed = false;
                _pendingRecheck = false;
                _debounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            }
        }
    }

    internal void TriggerChangeForTest() => OnNetworkAddressChanged(this, EventArgs.Empty);

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            if (_disposed || !_subscribed)
            {
                return;
            }
            if (_debounceTimer is null)
            {
                _debounceTimer = new Timer(OnDebounced, null, _debounceDelay, Timeout.InfiniteTimeSpan);
            }
            else
            {
                _debounceTimer.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnDebounced(object? state)
    {
        lock (_gate)
        {
            if (_disposed || !_subscribed)
            {
                return;
            }
            if (Interlocked.CompareExchange(ref _reloadRunning, 1, 0) != 0)
            {
                _pendingRecheck = true;
                return;
            }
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
                lock (_gate)
                {
                    Interlocked.Exchange(ref _reloadRunning, 0);
                    if (_pendingRecheck && !_disposed && _subscribed)
                    {
                        _pendingRecheck = false;
                        _debounceTimer?.Change(_debounceDelay, Timeout.InfiniteTimeSpan);
                    }
                }
            }
        });
    }

    internal async Task CheckAndSwitchAsync()
    {
        if (_isTransitioning())
        {
            // Keep the network change queued so we re-check after the active transition finishes.
            lock (_gate)
            {
                if (!_disposed && _subscribed)
                {
                    _pendingRecheck = true;
                }
            }
            return;
        }
        // Capture a consistent (generation, running state, profileId) tuple before any await.
        PlanState running;
        string currentInterface;
        string profileId;
        long publishedGeneration;
        bool hasRunning;
        lock (_planStore.SyncRoot)
        {
            hasRunning = _planStore.TryGetRunning(out running);
            if (hasRunning)
            {
                currentInterface = running.Plan.DirectInterface ?? string.Empty;
                profileId = running.ProfileId ?? string.Empty;
                publishedGeneration = running.PublishedGeneration;
            }
            else
            {
                currentInterface = string.Empty;
                profileId = string.Empty;
                publishedGeneration = 0;
            }
        }
        if (!hasRunning || string.IsNullOrWhiteSpace(currentInterface))
        {
            UpdateActiveState();
            return;
        }

        var expectedGeneration = publishedGeneration > 0 ? publishedGeneration : _getGeneration();
        if (_getGeneration() != expectedGeneration)
        {
            return;
        }
        if (_getSelectedProfileId() is { Length: > 0 } selectedId
            && !string.Equals(selectedId, profileId, StringComparison.Ordinal))
        {
            return;
        }

        var detected = _detectInterface();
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

        if (string.IsNullOrWhiteSpace(profileId))
        {
            return;
        }
        var profile = await _getProfile(profileId);
        if (profile is null)
        {
            return;
        }

        // Discard stale background detection if the user switched/stopped profiles during await.
        if (_isTransitioning() || _getGeneration() != expectedGeneration)
        {
            return;
        }
        if (_getSelectedProfileId() is { Length: > 0 } selectedAfterAwait
            && !string.Equals(selectedAfterAwait, profileId, StringComparison.Ordinal))
        {
            return;
        }
        lock (_planStore.SyncRoot)
        {
            if (!_planStore.TryGetRunning(out var current) || !ReferenceEquals(current, running))
            {
                return;
            }
        }

        Logging.SaveLog($"v2Flux network interface changed: '{currentInterface}' -> '{detected}'; hot-switching Xray");
        await _buildAndLoad(profile, expectedGeneration);
    }

    private static async Task BuildAndLoadAsync(PlanStore planStore, ProfileItem profile, long expectedGeneration)
    {
        var config = ConfigTextHandler.Config;
        var allResult = await CoreConfigContextBuilder.BuildAll(config, profile);
        if (!allResult.Success)
        {
            if (allResult.PreSocksResult?.Context.Node is { } preNode)
            {
                planStore.DiscardCandidate(preNode.IndexId, preNode.Port);
            }
            return;
        }
        if (CoreManager.Instance.LoadGeneration != expectedGeneration)
        {
            if (allResult.PreSocksResult?.Context.Node is { } stalePre)
            {
                planStore.DiscardCandidate(stalePre.IndexId, stalePre.Port);
            }
            return;
        }
        var loaded = await CoreManager.Instance.LoadCore(
            allResult.MainResult.Context,
            allResult.PreSocksResult?.Context,
            allowHotSwitch: true,
            showHotSwitchError: false,
            expectedGeneration: expectedGeneration,
            requestedProfileId: profile.IndexId);
        if (!loaded && allResult.PreSocksResult?.Context.Node is { } unusedPre)
        {
            planStore.DiscardCandidate(unusedPre.IndexId, unusedPre.Port);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _pendingRecheck = false;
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
