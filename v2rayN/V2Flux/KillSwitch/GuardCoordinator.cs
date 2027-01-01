using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;

namespace V2Flux.KillSwitch;

/// <summary>
/// One coordinator per platform guard managing both Kill Switch and Anti-Bypass WFP
/// over a single OS firewall session. The gate serializes firewall calls.
/// OFF, disarm and shutdown invalidate queued arms before waiting for the gate.
/// A crash or transition keeps protection through stop until successful start.
/// Failed cleanup leaves the platform state visible for a later retry.
/// </summary>
internal sealed class GuardCoordinator(IEgressGuard platform, Action beginShutdown, Func<Task> saveConfig)
{
    private enum GuardDecision { Arm, Disabled, Cancelled }
    private enum GuardHoldMode { None, ActiveTunnel, KillSwitchBlock }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateLock = new();
    private long _armRevision;
    private int _pendingDisarms;
    private bool _shuttingDown;
    private bool _keepOnStop;
    private bool _managedTunnelRunning;
    private GuardHoldMode _holdMode;
    private volatile string? _status;
    public bool CleanupPending => _cleanupPending;
    private volatile bool _cleanupPending;

    private static V2FluxItem Settings => ConfigTextHandler.Config.V2FluxItem ??= new();

    /// <summary>True only when the firewall is armed as a Kill Switch block (crash/transition).</summary>
    public bool IsArmed
    {
        get
        {
            lock (_stateLock)
            {
                return platform.IsArmed && _holdMode == GuardHoldMode.KillSwitchBlock;
            }
        }
    }

    /// <summary>True when the firewall is armed solely to prevent TUN bypass during a healthy tunnel.</summary>
    public bool IsAntiBypassArmed
    {
        get
        {
            lock (_stateLock)
            {
                return platform.IsArmed && _holdMode == GuardHoldMode.ActiveTunnel;
            }
        }
    }

    public bool IsPlatformArmed => platform.IsArmed;
    public string? Status => _status;

    public KillSwitchMode Mode
    {
        get
        {
            lock (_stateLock)
            {
                return Settings.GetEffectiveKillSwitchMode();
            }
        }
    }

    public bool Enabled => Mode == KillSwitchMode.Strict;

    public bool AntiBypassEnabled => Mode != KillSwitchMode.Off;

    private long? CaptureArmRevision()
    {
        lock (_stateLock) return _pendingDisarms == 0 ? _armRevision : null;
    }

    public async Task OnCoreFailedAsync(string reason, Action clearRunningController)
    {
        lock (_stateLock)
        {
            _managedTunnelRunning = false;
        }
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
            if (decision == GuardDecision.Arm)
            {
                if (!platform.IsArmed)
                {
                    await ArmEgressGuardUnderGateAsync(armRevision, GuardHoldMode.KillSwitchBlock);
                }
                else
                {
                    // Seamlessly promote an active Anti-Bypass session into a Kill Switch block without dropping the firewall session.
                    try
                    {
                        var promoteResult = await platform.PromoteToKillSwitchBlockAsync(BuildGuardOptions(GuardHoldMode.KillSwitchBlock));
                        if (!promoteResult.Ok)
                        {
                            Logging.SaveLog($"v2Flux guard promote warning: {promoteResult.Message}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logging.SaveLog($"v2Flux guard promote failed: {ex.GetType().Name}");
                    }
                    lock (_stateLock)
                    {
                        _holdMode = GuardHoldMode.KillSwitchBlock;
                    }
                    _status = $"{platform.PlatformName}: armed";
                }
            }

            lock (_stateLock)
            {
                decision = GetGuardDecision(armRevision);
                if (decision == GuardDecision.Arm)
                {
                    _keepOnStop = platform.IsArmed;
                    if (_keepOnStop)
                    {
                        _holdMode = GuardHoldMode.KillSwitchBlock;
                    }
                    notice = _keepOnStop
                        ? "Kill Switch: сеть заблокирована до снятия блокировки."
                        : $"Kill Switch не смог включиться: {_status ?? "неизвестная ошибка"}.";
                }
            }

            if (decision == GuardDecision.Disabled)
            {
                var wasKillSwitch = false;
                lock (_stateLock) wasKillSwitch = _holdMode == GuardHoldMode.KillSwitchBlock;
                var wasArmed = platform.IsArmed;
                var result = await DisarmEgressGuardUnderGateAsync(onlyIfArmed: true);
                if (result.Success)
                {
                    if (wasArmed && wasKillSwitch)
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
                return new RetResult(true, decision == GuardDecision.Disabled
                    ? "Kill Switch выключен."
                    : "Снятие Kill Switch уже выполняется.", null);
            }
            if (!platform.IsArmed)
            {
                await ArmEgressGuardUnderGateAsync(armRevision, GuardHoldMode.KillSwitchBlock);
            }
            else
            {
                try
                {
                    var promoteResult = await platform.PromoteToKillSwitchBlockAsync(BuildGuardOptions(GuardHoldMode.KillSwitchBlock));
                    if (!promoteResult.Ok)
                    {
                        Logging.SaveLog($"v2Flux guard transition promote warning: {promoteResult.Message}");
                    }
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"v2Flux guard transition promote failed: {ex.GetType().Name}");
                }
                lock (_stateLock) _holdMode = GuardHoldMode.KillSwitchBlock;
            }
            lock (_stateLock)
            {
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
            var hadStaleRules = GuardMarker.Exists();
            var result = await platform.RecoverStaleAsync();
            if (result.Ok && !platform.IsArmed)
            {
                lock (_stateLock)
                {
                    _holdMode = GuardHoldMode.None;
                    _keepOnStop = false;
                }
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
        => Settings.GetEffectiveKillSwitchMode() == KillSwitchMode.Strict;

    // Called with StateLock held. Config is the source of truth because the
    // options and first-run dialogs also write these settings directly.
    private GuardDecision GetGuardDecision(long? armRevision)
        => _shuttingDown || _pendingDisarms != 0 || armRevision != _armRevision
            ? GuardDecision.Cancelled
            : HardGuardEnabled() ? GuardDecision.Arm : GuardDecision.Disabled;

    private static EgressGuardOptions BuildGuardOptions(GuardHoldMode targetMode)
        => new(
            ServiceLib.Common.TunInterfaceProbe.GetActiveTunDeviceName(),
            ResolveMihomoPath() ?? string.Empty,
            AllowLan: Settings.KillSwitchAllowLan,
            AllowDhcp: true,
            XrayPath: ResolveXrayPath(),
            IsKillSwitchBlock: targetMode == GuardHoldMode.KillSwitchBlock);

    private async Task ArmEgressGuardUnderGateAsync(long? armRevision, GuardHoldMode targetMode)
    {
        var options = BuildGuardOptions(targetMode);
        try
        {
            Task<EgressGuardResult> arm;
            lock (_stateLock)
            {
                if (targetMode == GuardHoldMode.KillSwitchBlock && GetGuardDecision(armRevision) != GuardDecision.Arm)
                {
                    return;
                }
                if (targetMode == GuardHoldMode.ActiveTunnel && (_shuttingDown || Settings.GetEffectiveKillSwitchMode() == KillSwitchMode.Off || !_managedTunnelRunning))
                {
                    return;
                }
                arm = platform.ArmAsync(options);
            }
            var result = await arm;
            lock (_stateLock)
            {
                if (result.Ok && platform.IsArmed)
                {
                    _holdMode = targetMode;
                }
                else if (!platform.IsArmed)
                {
                    _holdMode = GuardHoldMode.None;
                }
            }
            _status = result.Ok && platform.IsArmed
                ? $"{platform.PlatformName}: armed"
                : $"guard error: {result.Message}";
        }
        catch (Exception ex)
        {
            lock (_stateLock) _holdMode = GuardHoldMode.None;
            _status = $"guard error: {ex.GetType().Name}";
        }
        Logging.SaveLog($"v2Flux guard ({targetMode}): {_status}");
    }

    public async Task OnCoreStartedAsync(bool isManagedTun = false)
    {
        RetResult? disarmResult = null;
        await _gate.WaitAsync();
        try
        {
            bool shouldArmAntiBypass;
            lock (_stateLock)
            {
                _managedTunnelRunning = isManagedTun;
                _keepOnStop = false;
                shouldArmAntiBypass = isManagedTun && Settings.GetEffectiveKillSwitchMode() != KillSwitchMode.Off && !_shuttingDown;
            }

            if (shouldArmAntiBypass)
            {
                if (string.Equals(platform.PlatformName, "linux/nftables", StringComparison.OrdinalIgnoreCase)
                    && Mode == KillSwitchMode.TunnelOnly
                    && !Environment.IsPrivilegedProcess
                    && string.IsNullOrEmpty(AppManager.Instance.LinuxSudoPwd))
                {
                    _status = "linux/nftables: skipped (no root/sudo)";
                    Logging.SaveLog($"v2Flux guard (ActiveTunnel): {_status}");
                    return;
                }
                // Always (re-)arm with the current TUN interface LUID/name and LAN policy:
                // after a crash or restart a previously armed session may lack the new TUN
                // interface or still reference a stale LUID / dynamic utun<N>.
                await ArmEgressGuardUnderGateAsync(armRevision: null, GuardHoldMode.ActiveTunnel);
                return;
            }

            disarmResult = await DisarmEgressGuardUnderGateAsync(onlyIfArmed: true);
        }
        finally
        {
            _gate.Release();
        }
        if (disarmResult is { Success: false }) NoticeManager.Instance.SendMessageEx(DisarmFailure(disarmResult));
    }

    public async Task OnCoreStoppedAsync()
    {
        RetResult result;
        await _gate.WaitAsync();
        try
        {
            lock (_stateLock)
            {
                _managedTunnelRunning = false;
                if (_keepOnStop && _holdMode == GuardHoldMode.KillSwitchBlock && GetGuardDecision(_armRevision) == GuardDecision.Arm)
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

    private async Task<RetResult> RequestDisarmAsync(bool turnOff = false, bool shutdown = false, bool disableAntiBypass = false)
    {
        lock (_stateLock)
        {
            if (turnOff)
            {
                var settings = Settings;
                settings.SetKillSwitchMode(!disableAntiBypass && settings.GetEffectiveKillSwitchMode() != KillSwitchMode.Off
                    ? KillSwitchMode.TunnelOnly
                    : KillSwitchMode.Off);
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
                bool keepForAntiBypass;
                lock (_stateLock)
                {
                    keepForAntiBypass = turnOff && !disableAntiBypass && !shutdown && _managedTunnelRunning
                        && Settings.GetEffectiveKillSwitchMode() != KillSwitchMode.Off && platform.IsArmed;
                    if (keepForAntiBypass)
                    {
                        // Demoting Strict -> TunnelOnly while the managed tunnel is healthy
                        // keeps the active-tunnel firewall session armed without dropping WFP.
                        _keepOnStop = false;
                        _holdMode = GuardHoldMode.ActiveTunnel;
                    }
                }
                if (keepForAntiBypass)
                {
                    return new RetResult(true, "Kill Switch переведён в режим защиты туннеля.", null);
                }

                var wasKillSwitch = false;
                lock (_stateLock) wasKillSwitch = _holdMode == GuardHoldMode.KillSwitchBlock;
                var wasArmed = platform.IsArmed;
                var result = await DisarmEgressGuardUnderGateAsync();
                if (!result.Success && (shutdown || turnOff))
                {
                    notice = DisarmFailure(result);
                }
                else if (shutdown && wasArmed && wasKillSwitch && result.Success)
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
        lock (_stateLock)
        {
            _keepOnStop = false;
        }
        if (onlyIfArmed && !platform.IsArmed && !_cleanupPending)
        {
            lock (_stateLock) _holdMode = GuardHoldMode.None;
            return new RetResult(true, "Kill Switch не активен.", null);
        }
        try
        {
            var result = await platform.DisarmAsync();
            if (result.Ok && !platform.IsArmed)
            {
                lock (_stateLock) _holdMode = GuardHoldMode.None;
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
        }
        return null;
    }

    public async Task<RetResult> SetKillSwitchModeAsync(KillSwitchMode mode)
    {
        RetResult result;
        if (mode == KillSwitchMode.Off)
        {
            result = await RequestDisarmAsync(turnOff: true, disableAntiBypass: true);
            await saveConfig();
            return result;
        }

        if (mode == KillSwitchMode.TunnelOnly)
        {
            lock (_stateLock)
            {
                Settings.SetKillSwitchMode(KillSwitchMode.TunnelOnly);
                _armRevision++;
                _pendingDisarms++;
            }
            try
            {
                await _gate.WaitAsync();
                try
                {
                    bool shouldArm;
                    bool keepArmed;
                    lock (_stateLock)
                    {
                        keepArmed = _managedTunnelRunning && !_shuttingDown && platform.IsArmed;
                        if (keepArmed)
                        {
                            _keepOnStop = false;
                            _holdMode = GuardHoldMode.ActiveTunnel;
                        }
                        shouldArm = _managedTunnelRunning && !_shuttingDown && !platform.IsArmed;
                    }

                    if (keepArmed)
                    {
                        result = new RetResult(true, _status ?? "armed", null);
                    }
                    else if (shouldArm)
                    {
                        await ArmEgressGuardUnderGateAsync(armRevision: null, GuardHoldMode.ActiveTunnel);
                        result = platform.IsArmed
                            ? new RetResult(true, _status ?? "armed", null)
                            : new RetResult(false, _status ?? "не удалось включить защиту туннеля", null);
                    }
                    else
                    {
                        result = await DisarmEgressGuardUnderGateAsync(onlyIfArmed: true);
                    }
                }
                finally
                {
                    _gate.Release();
                }
            }
            finally
            {
                lock (_stateLock) _pendingDisarms--;
            }
            await saveConfig();
            return result;
        }

        // KillSwitchMode.Strict: includes ActiveTunnel protection while running + KillSwitchBlock on failure.
        result = new(true, null, null);
        bool needsArm;
        lock (_stateLock)
        {
            Settings.SetKillSwitchMode(KillSwitchMode.Strict);
            needsArm = _managedTunnelRunning && !platform.IsArmed && !_shuttingDown;
        }
        if (needsArm)
        {
            await _gate.WaitAsync();
            try
            {
                bool stillNeedsArm;
                lock (_stateLock)
                {
                    stillNeedsArm = _managedTunnelRunning && !platform.IsArmed && !_shuttingDown
                        && Settings.GetEffectiveKillSwitchMode() != KillSwitchMode.Off;
                }
                if (stillNeedsArm)
                {
                    await ArmEgressGuardUnderGateAsync(armRevision: null, GuardHoldMode.ActiveTunnel);
                    result = platform.IsArmed
                        ? new RetResult(true, _status ?? "armed", null)
                        : new RetResult(false, _status ?? "не удалось включить защиту туннеля", null);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        await saveConfig();
        return result;
    }

    public async Task<RetResult> SetKillSwitchAsync(bool enabled)
    {
        if (enabled)
        {
            return await SetKillSwitchModeAsync(KillSwitchMode.Strict);
        }
        var result = await RequestDisarmAsync(turnOff: true, disableAntiBypass: false);
        await saveConfig();
        return result;
    }

    public Task<RetResult> SetAntiBypassAsync(bool enabled)
        => SetKillSwitchModeAsync(enabled
            ? (Mode == KillSwitchMode.Strict ? KillSwitchMode.Strict : KillSwitchMode.TunnelOnly)
            : KillSwitchMode.Off);

    public async Task<RetResult> RefreshIfArmedAsync()
    {
        await _gate.WaitAsync();
        try
        {
            GuardHoldMode currentMode;
            long? armRevision;
            lock (_stateLock)
            {
                if (!platform.IsArmed || _shuttingDown || _holdMode == GuardHoldMode.None)
                {
                    return new RetResult(true, null, null);
                }
                currentMode = _holdMode;
                armRevision = currentMode == GuardHoldMode.KillSwitchBlock ? _armRevision : null;
            }
            await ArmEgressGuardUnderGateAsync(armRevision, currentMode);
            return platform.IsArmed
                ? new RetResult(true, _status ?? "armed", null)
                : new RetResult(false, _status ?? "не удалось обновить правила защиты", null);
        }
        finally
        {
            _gate.Release();
        }
    }
}
