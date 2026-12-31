#nullable enable
namespace ServiceLib.V2Flux.Application;

/// <summary>
/// Owns TUN transition intent, re-entrancy protection, preflight synchronization,
/// and enable/disable orchestration outside StatusBarViewModel.
/// </summary>
internal sealed class TunTransitionCoordinator
{
    private static readonly TimeSpan TunPreflightWait = TimeSpan.FromSeconds(15);

    private readonly Config _config;
    private readonly TunIntent _intent;
    private readonly Action<bool> _setTunUi;
    private readonly Action<string> _beginBusy;
    private readonly Action<string> _updateBusy;
    private readonly Action _endBusy;
    private readonly Action _publishReload;
    private readonly Action<string> _notify;
    private readonly Func<string, Task<bool>> _confirmDisable;
    private readonly Func<Task<TunActivationResult>> _requestPrivileges;
    private readonly Func<Task<ConnectionResult>> _disconnect;
    private readonly Func<bool> _isPairAlive;
    private readonly Func<Task<int>> _saveConfig;
    private readonly Func<bool> _hasPrivileges;
    private readonly Func<bool> _isWindows;
    private readonly TaskCompletionSource _preflightTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _stateLock = new();

    private bool _preflightRunning;
    private bool _preflightReady;
    private bool _toggleBusy;
    private bool _reloadPending;
    private Task? _activeLoopTask;

    internal long Revision => _intent.Current.Revision;
    internal bool PreflightReady
    {
        get
        {
            lock (_stateLock) return _preflightReady;
        }
    }

    internal TunTransitionCoordinator(
        Config config,
        bool initialDesired,
        Action<bool> setTunUi,
        Action<string> beginBusy,
        Action<string> updateBusy,
        Action endBusy,
        Action publishReload,
        Action<string> notify,
        Func<string, Task<bool>> confirmDisable,
        Func<Task<TunActivationResult>> requestPrivileges,
        Func<Task<ConnectionResult>> disconnect,
        Func<bool> isPairAlive,
        Func<Task<int>> saveConfig,
        Func<bool>? hasPrivileges = null,
        Func<bool>? isWindows = null)
    {
        _config = config;
        _intent = new(initialDesired);
        _setTunUi = setTunUi;
        _beginBusy = beginBusy;
        _updateBusy = updateBusy;
        _endBusy = endBusy;
        _publishReload = publishReload;
        _notify = notify;
        _confirmDisable = confirmDisable;
        _requestPrivileges = requestPrivileges;
        _disconnect = disconnect;
        _isPairAlive = isPairAlive;
        _saveConfig = saveConfig;
        _hasPrivileges = hasPrivileges ?? TunActivation.HasPrivileges;
        _isWindows = isWindows ?? Utils.IsWindows;
    }

    internal void RequestIntent(bool desired) => _intent.TryRequest(desired);

    internal bool CanReloadExistingTunnel(long expectedRevision)
    {
        bool busy;
        lock (_stateLock) busy = _toggleBusy;
        return _intent.CanReloadExistingTunnel(_config.TunModeItem.EnableTun, busy, expectedRevision);
    }

    /// <summary>Request ON/OFF for explicit profile activation, unless a newer switch intent superseded it.</summary>
    internal async Task<bool> SetDesiredAsync(bool desired, long expectedRevision)
    {
        if (!_intent.TryRequest(desired, expectedRevision))
        {
            return false;
        }
        if (desired)
        {
            lock (_stateLock) _reloadPending = true;
        }
        _setTunUi(desired);
        await RunTransitionLoopAsync();
        return _config.TunModeItem.EnableTun == desired && _intent.Current.Desired == desired;
    }

    internal async Task RunTransitionLoopAsync()
    {
        TaskCompletionSource tcs;
        while (true)
        {
            Task? active;
            lock (_stateLock)
            {
                if (_activeLoopTask is { } running)
                {
                    active = running;
                }
                else
                {
                    if (!_reloadPending && _config.TunModeItem.EnableTun == _intent.Current.Desired)
                    {
                        return;
                    }
                    _toggleBusy = true;
                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _activeLoopTask = tcs.Task;
                    break;
                }
            }
            await active;
        }

        var reload = false;
        try
        {
            _beginBusy(_intent.Current.Desired ? V2FluxText.TunBusyEnabling : V2FluxText.TunBusyDisabling);
            while (_config.TunModeItem.EnableTun != _intent.Current.Desired)
            {
                var request = _intent.Current;
                _updateBusy(request.Desired ? V2FluxText.TunBusyEnabling : V2FluxText.TunBusyDisabling);
                if (request.Desired) await ApplyOnAsync(request);
                else await ApplyOffAsync(request);
            }
        }
        finally
        {
            lock (_stateLock)
            {
                reload = _reloadPending && _intent.Current.Desired
                    && _config.TunModeItem.EnableTun;
                _reloadPending = false;
            }
            try
            {
                try
                {
                    if (reload && _hasPrivileges()) _publishReload();
                }
                finally
                {
                    _endBusy();
                }
            }
            finally
            {
                lock (_stateLock)
                {
                    _toggleBusy = false;
                    _activeLoopTask = null;
                }
                tcs.TrySetResult();
            }
        }
    }

    private void RestoreUi(TunIntentSnapshot request, bool persisted)
    {
        if (_intent.TryRestore(request, persisted)) _setTunUi(persisted);
    }

    private async Task ApplyOffAsync(TunIntentSnapshot request)
    {
        var result = await TunDeactivation.DisableAsync(_intent, request,
            _config.V2FluxItem?.ConfirmTunDisable != false,
            () => _confirmDisable(V2FluxText.TunDisableConfirm),
            _disconnect);
        switch (result.Status)
        {
            case TunDeactivationStatus.Cancelled:
                RestoreUi(request, true);
                if (_intent.Current.Desired && !_isPairAlive())
                {
                    lock (_stateLock) _reloadPending = true;
                }
                break;
            case TunDeactivationStatus.Failed:
                RestoreUi(request, _config.TunModeItem.EnableTun);
                _notify(result.Message ?? V2FluxText.TunDisableFailed);
                break;
            case TunDeactivationStatus.Disconnected:
                _notify(V2FluxText.TunDisabled);
                break;
        }
    }

    private async Task ApplyOnAsync(TunIntentSnapshot request)
    {
        var result = await TunActivation.EnableAsync(_config, _intent, _requestPrivileges, _saveConfig);
        switch (result)
        {
            case TunActivationResult.Ready:
                lock (_stateLock) _reloadPending = true;
                _notify(V2FluxText.TunEnabled);
                break;
            case TunActivationResult.SaveFailed:
            case TunActivationResult.Denied:
            case TunActivationResult.RestoreFailed:
                RestoreUi(request, _config.TunModeItem.EnableTun);
                _notify(result switch
                {
                    TunActivationResult.SaveFailed => V2FluxText.TunEnableSaveFailed,
                    TunActivationResult.RestoreFailed => V2FluxText.TunEnableRestoreFailed,
                    _ => V2FluxText.TunEnablePrivilegesDenied
                });
                break;
        }
    }

    internal void MarkPreflightReady()
    {
        lock (_stateLock) _preflightReady = true;
        _preflightTcs.TrySetResult();
    }

    private async Task WaitForPreflightAsync()
    {
        if (PreflightReady)
        {
            return;
        }
        try
        {
            await _preflightTcs.Task.WaitAsync(TunPreflightWait);
        }
        catch (TimeoutException)
        {
            Logging.SaveLog("TunTransitionCoordinator: TUN preflight handlers did not become ready in time");
        }
    }

    /// <summary>
    /// Startup restore for a persisted TUN=ON position. Missing privileges are
    /// requested without rewriting the saved position: if elevation/sudo is
    /// cancelled the switch stays ON (pending) and the app keeps running.
    /// </summary>
    internal async Task<TunActivationResult> EnsureStartupPrivilegesAsync()
    {
        if (_config.TunModeItem.EnableTun != true)
        {
            return TunActivationResult.Superseded;
        }
        lock (_stateLock)
        {
            if (_preflightRunning)
            {
                return TunActivationResult.Superseded;
            }
            if (_hasPrivileges())
            {
                return TunActivationResult.Ready;
            }
            _preflightRunning = true;
        }
        try
        {
            if (!_isWindows()) await WaitForPreflightAsync();
            var result = await _requestPrivileges();
            if (result == TunActivationResult.Denied)
                _notify(V2FluxText.TunStartupPrivilegesDenied);
            return result;
        }
        finally
        {
            lock (_stateLock) _preflightRunning = false;
        }
    }
}
