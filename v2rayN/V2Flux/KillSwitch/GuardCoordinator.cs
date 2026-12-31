using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;

namespace V2Flux.KillSwitch;

/// <summary>
/// One coordinator per platform guard. The gate serializes firewall calls.
/// OFF, disarm and shutdown invalidate queued arms before waiting for the gate.
/// A crash or transition keeps protection through stop until successful start.
/// Failed cleanup leaves the platform state visible for a later retry.
/// </summary>
internal sealed class GuardCoordinator(IEgressGuard platform, Action beginShutdown, Func<Task> saveConfig)
{
    private enum GuardDecision { Arm, Disabled, Cancelled }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private long _armRevision;
    private int _pendingDisarms;
    private bool _shuttingDown;
    private bool _keepOnStop;
    private volatile string? _status;
    public bool CleanupPending => _cleanupPending;
    private volatile bool _cleanupPending;

    private static V2FluxItem Settings => ConfigTextHandler.Config.V2FluxItem ??= new();
    public bool IsArmed => platform.IsArmed;
    public string? Status => _status;
    public bool Enabled
    {
        get
        {
            lock (_stateLock)
            {
                Settings.NormalizeKillSwitch();
                return Settings.KillSwitchEnabled;
            }
        }
    }

    private long? CaptureArmRevision()
    {
        lock (_stateLock) return _pendingDisarms == 0 ? _armRevision : null;
    }

    public async Task OnCoreFailedAsync(string reason, Action clearRunningController)
    {
        var armRevision = CaptureArmRevision();
        clearRunningController();
        // A failed retry can arrive while a previous crash is still arming.
        // Never enqueue cleanup here, even if the platform still reports idle.
        // For "start-failed", only reconcile an already-armed transition guard.
        if (reason is not ("unexpected-core-exit" or "tun-lost")
            && !(reason == "start-failed" && platform.IsArmed))
        {
            return;
        }

        string? notice = null;
        await _gate.WaitAsync();
        try
        {
            GuardDecision decision;
            lock (_stateLock) decision = GetGuardDecision(armRevision);
            if (decision == GuardDecision.Arm && !platform.IsArmed)
            {
                await ArmEgressGuardUnderGateAsync(armRevision);
            }

            lock (_stateLock)
            {
                // The platform call can be asynchronous. Settings may have
                // changed during it, including via the settings dialog.
                decision = GetGuardDecision(armRevision);
                if (decision == GuardDecision.Arm)
                {
                    _keepOnStop = platform.IsArmed;
                    notice = _keepOnStop
                        ? "Kill Switch: сеть заблокирована до снятия блокировки."
                        : $"Kill Switch не смог включиться: {_status ?? "неизвестная ошибка"}.";
                }
            }

            if (decision == GuardDecision.Disabled)
            {
                // Tell the user only when Kill Switch was actually armed.
                var wasArmed = platform.IsArmed;
                var result = await DisarmEgressGuardUnderGateAsync(onlyIfArmed: true);
                if (result.Success)
                {
                    if (wasArmed)
                    {
                        notice = "Kill Switch выключен в настройках.";
                    }
                }
                else
                {
                    notice = DisarmFailure(result);
                }
            }
            // Cancelled is not an arm failure. The pending OFF/exit/disarm owns cleanup.
        }
        finally
        {
            _gate.Release();
        }
        if (notice is not null) NoticeManager.Instance.SendMessageEx(notice);
    }

    public Task<RetResult> DisarmHardKillSwitchAsync() => RequestDisarmAsync();

    public async Task<RetResult> ArmTransitionGuardAsync()
    {
        if (!HardGuardEnabled())
        {
            return new RetResult(true, "Kill Switch выключен.", null);
        }
        var armRevision = CaptureArmRevision();
        await _gate.WaitAsync();
        try
        {
            GuardDecision decision;
            lock (_stateLock) decision = GetGuardDecision(armRevision);
            if (decision != GuardDecision.Arm)
            {
                // OFF/exit/disarm is already in progress: do not fight the
                // explicit user action; the transition proceeds without a
                // transition guard.
                return new RetResult(true, decision == GuardDecision.Disabled
                    ? "Kill Switch выключен."
                    : "Снятие Kill Switch уже выполняется.", null);
            }
            if (!platform.IsArmed)
            {
                await ArmEgressGuardUnderGateAsync(armRevision);
            }
            lock (_stateLock)
            {
                // StopPairAsync -> OnCoreStoppedAsync keeps an armed guard only
                // when KeepOnStop is set; this is what closes the TUN gap.
                _keepOnStop = platform.IsArmed;
            }
            return platform.IsArmed
                ? new RetResult(true, _status ?? "armed", null)
                : new RetResult(false, _status ?? "не удалось взвести Kill Switch", null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecoverEgressGuardAsync()
    {
        string? notice = null;
        await _gate.WaitAsync();
        try
        {
            // The marker survives a crash and means firewall rules may still be
            // active. Recovery failure must be visible: otherwise the user sees
            // a working client with no network and no explanation.
            var hadStaleRules = GuardMarker.Exists();
            var result = await platform.RecoverStaleAsync();
            if (result.Ok && !platform.IsArmed)
            {
                _cleanupPending = false;
                _status = null;
                if (hadStaleRules)
                {
                    Logging.SaveLog("v2Flux hard kill switch: stale rules from a previous run were removed");
                }
                return;
            }

            _cleanupPending = hadStaleRules || platform.IsArmed;
            _status = result.Ok ? "guard recovery: still armed" : $"guard recovery: {result.Message}";
            Logging.SaveLog($"v2Flux kill switch: {_status}");
            if (hadStaleRules)
            {
                notice =
                    "Обнаружены правила Kill Switch от предыдущего запуска, снять их автоматически не удалось. "
                    + "Сеть может быть заблокирована. Запустите v2Flux от администратора/root и нажмите "
                    + "«Снять Kill Switch» в настройках.";
            }
        }
        catch (Exception ex)
        {
            _cleanupPending = true;
            _status = $"guard recovery: {ex.GetType().Name}";
            Logging.SaveLog($"v2Flux kill switch: {_status}");
            notice =
                "Не удалось проверить остатки правил Kill Switch. Если сеть не работает, запустите v2Flux "
                + "от администратора/root и нажмите «Снять Kill Switch» в настройках.";
        }
        finally
        {
            _gate.Release();
        }
        if (notice is not null) NoticeManager.Instance.SendMessageAndEnqueue(notice);
    }

    public Task OnAppClosingAsync() => RequestDisarmAsync(shutdown: true);

    private bool HardGuardEnabled()
    {
        var settings = Settings;
        settings.NormalizeKillSwitch();
        return settings.KillSwitchEnabled;
    }

    // Called with StateLock held. Config is the source of truth because the
    // options and first-run dialogs also write these settings directly.
    private GuardDecision GetGuardDecision(long? armRevision)
        => _shuttingDown || _pendingDisarms != 0 || armRevision != _armRevision
            ? GuardDecision.Cancelled
            : HardGuardEnabled() ? GuardDecision.Arm : GuardDecision.Disabled;

    private async Task ArmEgressGuardUnderGateAsync(long? armRevision)
    {
        var options = new EgressGuardOptions(ServiceLib.Common.TunInterfaceProbe.GetActiveTunDeviceName(), ResolveMihomoPath() ?? string.Empty,
            AllowLan: Settings.KillSwitchAllowLan, AllowDhcp: true, XrayPath: ResolveXrayPath());
        try
        {
            Task<EgressGuardResult> arm;
            lock (_stateLock)
            {
                // This check and dispatch are ordered with OFF/exit/disarm.
                if (GetGuardDecision(armRevision) != GuardDecision.Arm)
                {
                    return;
                }
                arm = platform.ArmAsync(options);
            }
            var result = await arm;
            _status = result.Ok && platform.IsArmed
                ? $"{platform.PlatformName}: armed"
                : $"guard error: {result.Message}";
        }
        catch (Exception ex)
        {
            _status = $"guard error: {ex.GetType().Name}";
        }
        Logging.SaveLog($"v2Flux kill switch: {_status}");
    }

    public Task OnCoreStartedAsync() => ClearEgressGuardAsync(keepAfterCrash: false);
    public Task OnCoreStoppedAsync() => ClearEgressGuardAsync(keepAfterCrash: true);

    private async Task ClearEgressGuardAsync(bool keepAfterCrash)
    {
        RetResult result;
        await _gate.WaitAsync();
        try
        {
            lock (_stateLock)
            {
                if (keepAfterCrash && _keepOnStop && GetGuardDecision(_armRevision) == GuardDecision.Arm)
                {
                    return;
                }
            }
            result = await DisarmEgressGuardUnderGateAsync(onlyIfArmed: true);
        }
        finally
        {
            _gate.Release();
        }
        if (!result.Success) NoticeManager.Instance.SendMessageEx(DisarmFailure(result));
    }

    private async Task<RetResult> RequestDisarmAsync(bool turnOff = false, bool shutdown = false)
    {
        lock (_stateLock)
        {
            if (turnOff)
            {
                var settings = Settings;
                settings.KillSwitchEnabled = false;
                settings.KillSwitchPausedUntil = null;
            }
            _shuttingDown |= shutdown;
            _armRevision++;
            _pendingDisarms++;
        }
        string? notice = null;
        try
        {
            if (shutdown) beginShutdown();
            await _gate.WaitAsync();
            try
            {
                var wasArmed = platform.IsArmed;
                var result = await DisarmEgressGuardUnderGateAsync();
                if (!result.Success && (shutdown || turnOff))
                {
                    notice = DisarmFailure(result);
                }
                else if (shutdown && wasArmed && result.Success)
                {
                    notice = "Kill Switch снят. После закрытия v2Flux трафик пойдёт через сеть пользователя.";
                }
                return result;
            }
            finally
            {
                _gate.Release();
            }
        }
        finally
        {
            lock (_stateLock) _pendingDisarms--;
            if (notice is not null) NoticeManager.Instance.SendMessageEx(notice);
        }
    }

    private async Task<RetResult> DisarmEgressGuardUnderGateAsync(bool onlyIfArmed = false)
    {
        // A failed cleanup must remain eligible for retry on stop/shutdown.
        // IsArmed remains the platform's report of the actual firewall state.
        lock (_stateLock) _keepOnStop = false;
        if (onlyIfArmed && !platform.IsArmed && !_cleanupPending)
        {
            return new RetResult(true, "Kill Switch не активен.", null);
        }
        try
        {
            var result = await platform.DisarmAsync();
            if (result.Ok && !platform.IsArmed)
            {
                _cleanupPending = false;
                _status = null;
                return new RetResult(true, "Kill Switch снят.", null);
            }
            _status = result.Ok ? "guard disarm: still armed" : $"guard disarm: {result.Message}";
        }
        catch (Exception ex)
        {
            _status = $"guard disarm: {ex.GetType().Name}";
        }
        _cleanupPending = true;
        Logging.SaveLog($"v2Flux kill switch: {_status}");
        return new RetResult(false, _status, null);
    }

    private static string DisarmFailure(RetResult result)
        => $"Не удалось снять Kill Switch: {result.Msg}. Сеть может оставаться заблокированной.";

    private static string? ResolveMihomoPath() => ResolveCorePath(ECoreType.mihomo);

    private static string? ResolveXrayPath() => ResolveCorePath(ECoreType.Xray);

    private static string? ResolveCorePath(ECoreType coreType)
    {
        try
        {
            var info = CoreInfoManager.Instance.GetCoreInfo(coreType);
            foreach (var name in info?.CoreExes ?? [])
            {
                var path = Utils.GetBinPath(Utils.GetExeName(name), coreType.ToString());
                if (File.Exists(path))
                {
                    return path;
                }
            }
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux core path lookup failed: {ex.GetType().Name}");
            // The guard refuses to arm without the exact core path
        }
        return null;
    }

    public async Task<RetResult> SetKillSwitchAsync(bool enabled)
    {
        RetResult result;
        if (!enabled)
        {
            result = await RequestDisarmAsync(turnOff: true);
        }
        else
        {
            lock (_stateLock)
            {
                var settings = Settings;
                settings.KillSwitchHard = null;
                settings.KillSwitchEnabled = true;
                settings.KillSwitchPausedUntil = null;
            }
            result = new(true, null, null);
        }
        await saveConfig();
        return result;
    }
}
