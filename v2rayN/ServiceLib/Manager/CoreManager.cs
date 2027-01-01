using ServiceLib.V2Flux.Runtime;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("V2Flux.Tests")]

namespace ServiceLib.Manager;

/// <summary>
/// Core process processing class
/// </summary>
public partial class CoreManager
{
    private static readonly Lazy<CoreManager> _instance = new(() => new());
    public static CoreManager Instance => _instance.Value;
    private Config _config;

    [SupportedOSPlatform("windows")]
    private WindowsJobService? _processJob;

    private volatile ProcessService? _processService;
    private volatile ProcessService? _processPreService;
    private volatile bool _linuxSudo = false;
    private readonly CoreLifecycle _lifecycle = new();
    private DateTime _startedAtUtc;
    private volatile bool _runningPairUsesTun;
    private string? _runningProfileId; // Accessed via Volatile.Read/Write.
    private volatile string? _runningMainConfigContent;
    private TunWatchdog? _tunWatchdog; // Accessed via Volatile.Read / Interlocked.Exchange.
    private Func<bool, string, Task>? _updateFunc;
    private volatile bool _lastLoadHotSwitchFailed;
    private volatile bool _lastLoadCandidatePortBusy;
    private const string _tag = "CoreHandler";

    /// <summary>True when the last LoadCore attempt failed in the hot-switch path.</summary>
    public bool LastLoadHotSwitchFailed => _lastLoadHotSwitchFailed;
    public bool LastLoadCandidatePortBusy => _lastLoadCandidatePortBusy;

    public async Task Init(Config config, Func<bool, string, Task> updateFunc)
    {
        _config = config;
        _updateFunc = updateFunc;

        //Copy the bin folder to the storage location (for init)
        if (Environment.GetEnvironmentVariable(Global.LocalAppData) == "1")
        {
            var fromPath = Utils.GetBaseDirectory("bin");
            var toPath = Utils.GetBinPath("");
            if (fromPath != toPath)
            {
                BundleBinSync.SyncBundleBin(fromPath, toPath);
            }
        }

        if (Utils.IsNonWindows())
        {
            var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
            foreach (var it in coreInfo)
            {
                if (it.CoreType == ECoreType.v2rayN)
                {
                    if (Utils.UpgradeAppExists(out var upgradeFileName))
                    {
                        await Utils.SetLinuxChmod(upgradeFileName);
                    }
                    continue;
                }

                foreach (var name in it.CoreExes)
                {
                    var exe = Utils.GetBinPath(Utils.GetExeName(name), it.CoreType.ToString());
                    if (File.Exists(exe))
                    {
                        await Utils.SetLinuxChmod(exe);
                    }
                }
            }
        }
    }

    private volatile bool _isManagedCoreRunning;
    public bool IsManagedCoreRunning { get => _isManagedCoreRunning; private set => _isManagedCoreRunning = value; }
    public bool IsTransitioning => _lifecycle.IsTransitioning || _applyingRules;
    internal bool IsStopping => _lifecycle.IsStopping;
    private volatile bool _applyingRules;
    private volatile string? _lastError;
    internal string? LastError { get => _lastError; private set => _lastError = value; }
    internal EventChannel<RxVoid> RuntimeChanged { get; } = new();

    internal void ReportPreparationFailure(long generation, string error)
    {
        lock (_lifecycle.RequestLock)
        {
            if (_lifecycle.ShuttingDown || generation != LoadGeneration || IsTransitioning)
            {
                return;
            }
            LastError = error;
        }
        NotifyRuntimeChanged();
    }

    public void NotifyGuardChanged() => NotifyRuntimeChanged();

    private void NotifyRuntimeChanged()
    {
        try { RuntimeChanged.Publish(RxVoid.Default); }
        catch (Exception ex) { Logging.SaveLog(_tag, ex); }
    }
    internal bool RunningPairUsesTun => _runningPairUsesTun;
    public long LoadGeneration => _lifecycle.Generation;
    internal long LastLoadGeneration => _lifecycle.LastLoadGeneration;
    public string? RunningProfileId => Volatile.Read(ref _runningProfileId);

    /// <summary>Local process readiness, including the managed pre-core.</summary>
    public bool IsCorePairAlive => _processService is { HasExited: false }
        && (IsManagedCoreRunning ? _processPreService is { HasExited: false } : _processPreService is null or { HasExited: false });

    /// <summary>True only when a managed pair is running and its TUN adapter is actually up.</summary>
    public bool IsTunInterfacePresent
        => _runningPairUsesTun && ServiceLib.Common.TunInterfaceProbe.IsUp(ServiceLib.Common.TunInterfaceProbe.GetActiveTunDeviceName());

    /// <summary>Captures O(1) working-set / RSS snapshot for the UI process and active core pair.</summary>
    public ServiceLib.V2Flux.ProcessMemorySnapshot CaptureProcessMemorySnapshot()
    {
        var uiName = Path.GetFileName(Environment.ProcessPath) ?? "v2Flux";
        var uiBytes = ServiceLib.V2Flux.ProcessMemoryMonitor.TryReadWorkingSetBytes(Environment.ProcessId);

        var main = _processService;
        var mainName = ResolveCoreFileName(main, ECoreType.Xray);
        var mainBytes = main?.TryGetWorkingSetBytes();

        var pre = _processPreService;
        var preName = ResolveCoreFileName(pre, ECoreType.mihomo);
        var preBytes = pre?.TryGetWorkingSetBytes();

        var total = (uiBytes ?? 0) + (mainBytes ?? 0) + (preBytes ?? 0);
        return new ServiceLib.V2Flux.ProcessMemorySnapshot(
            new ServiceLib.V2Flux.ProcessMemoryEntry(uiName, uiBytes),
            new ServiceLib.V2Flux.ProcessMemoryEntry(mainName, mainBytes),
            new ServiceLib.V2Flux.ProcessMemoryEntry(preName, preBytes),
            total);
    }

    private static string ResolveCoreFileName(ProcessService? proc, ECoreType fallbackCoreType)
    {
        var runningName = proc?.FileName;
        if (!string.IsNullOrWhiteSpace(runningName)
            && !runningName.Equals("sudo", StringComparison.OrdinalIgnoreCase)
            && !runningName.Equals("sh", StringComparison.OrdinalIgnoreCase)
            && !runningName.Equals("bash", StringComparison.OrdinalIgnoreCase)
            && !runningName.Equals("osascript", StringComparison.OrdinalIgnoreCase))
        {
            return runningName;
        }

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(fallbackCoreType);
        if (coreInfo?.CoreExes is { Count: > 0 })
        {
            var coreDir = coreInfo.CoreType.ToString();
            foreach (var name in coreInfo.CoreExes)
            {
                var exePath = Utils.GetBinPath(Utils.GetExeName(name), coreDir);
                if (File.Exists(exePath))
                {
                    return Path.GetFileName(exePath);
                }
            }

            var firstExe = coreInfo.CoreExes.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(firstExe))
            {
                return Utils.GetExeName(firstExe);
            }
        }

        return fallbackCoreType.ToString();
    }

    /// <summary>Invalidates queued and in-flight loads without stopping the current pair.</summary>
    public void CancelPendingLoad() => _lifecycle.CancelPendingLoad();

    /// <summary>Prevents any further loads while the application is exiting.</summary>
    public void BeginShutdown() => _lifecycle.CancelPendingLoad(shutdown: true);

    /// <summary>Serialize managed controller updates with all core lifecycle operations.</summary>
    public async Task<RetResult> RunHotReloadAsync(Func<Task<RetResult>> apply)
    {
        Task turn;
        lock (_lifecycle.RequestLock)
        {
            if (_lifecycle.ShuttingDown)
            {
                return new RetResult(false, "Application is shutting down.", null);
            }
            turn = _lifecycle.Gate.WaitAsync();
        }

        await turn;
        try
        {
            lock (_lifecycle.RequestLock)
            {
                if (_lifecycle.ShuttingDown)
                {
                    return new RetResult(false, "Application is shutting down.", null);
                }
            }
            _applyingRules = true;
            NotifyRuntimeChanged();
            var result = await apply();
            if (!result.Success) _tunWatchdog?.RequestPortCheck();
            return result;
        }
        finally
        {
            _applyingRules = false;
            _lifecycle.Gate.Release();
            NotifyRuntimeChanged();
        }
    }

    /// <param name="mainContext">Resolved main context (with pre-socks ports already merged if applicable).</param>
    /// <param name="preContext">Optional pre-socks context passed to <see cref="CoreStartPreService"/>.</param>
    /// <param name="allowHotSwitch">False forces a full reload (used as a fallback after a failed hot-switch).</param>
    /// <param name="showHotSwitchError">False suppresses the modal error when the caller will retry with a full reload.</param>
    public async Task<bool> LoadCore(CoreConfigContext? mainContext, CoreConfigContext? preContext,
        bool allowHotSwitch = true, bool showHotSwitchError = true, long? expectedGeneration = null, bool allowPortRetry = false, string? requestedProfileId = null)
    {
        var load = await _lifecycle.BeginLoadAsync(expectedGeneration);
        if (load is null)
        {
            return false;
        }

        NotifyRuntimeChanged();
        _lastLoadHotSwitchFailed = false;
        _lastLoadCandidatePortBusy = false;
        try
        {
            load.Token.ThrowIfCancellationRequested();
            if (mainContext is null)
            {
                LastError = "missing-config";
                await UpdateFunc(true, "Не удалось построить конфигурацию. Проверьте активный профиль и настройки TUN.");
                return false;
            }
            using var launch = new Launch(mainContext, preContext, load, _config);
            var started = await RunLaunchAsync(launch, requestedProfileId, allowHotSwitch, showHotSwitchError, allowPortRetry);
            if (!load.Token.IsCancellationRequested)
                LastError = started ? null : LaunchFailure;
            return started;
        }
        catch (OperationCanceledException) when (load.Token.IsCancellationRequested || _config?.TunModeItem?.EnableTun == false)
        {
            return false;
        }
        catch (Exception ex)
        {
            LastError = LaunchFailure;
            Logging.SaveLog($"CoreLoadFailed: {ex.GetType().Name}");
            V2FluxDiagnosticRecorder.Record("core-load", $"CoreLoadFailed: {ex.GetType().Name}: {ex.Message}");
            await UpdateFunc(true, ResUI.FailedToRunCore);
            return false;
        }
        finally
        {
            load.Dispose();
            NotifyRuntimeChanged();
        }
    }

    internal LocalReadiness? ManagedPorts => Volatile.Read(ref _tunWatchdog)?.Ports;

    private void StartTunWatchdog()
    {
        StopTunWatchdog();
        var watchdog = new TunWatchdog();
        Volatile.Write(ref _tunWatchdog, watchdog);
        _ = watchdog.RunAsync(_startedAtUtc, () => CanMonitorTun(watchdog), NotifyRuntimeChanged, () => HandleTunLostAsync(watchdog));
    }

    private void StopTunWatchdog() => Interlocked.Exchange(ref _tunWatchdog, null)?.Dispose();

    private bool CanMonitorTun(TunWatchdog watchdog)
        => ReferenceEquals(Volatile.Read(ref _tunWatchdog), watchdog)
            && !_lifecycle.ShuttingDown && IsManagedCoreRunning && _runningPairUsesTun
            && _config?.TunModeItem?.EnableTun != false;

    private async Task HandleTunLostAsync(TunWatchdog watchdog)
    {
        string? tunLostMsg = null;
        var notifyDirect = false;
        await _lifecycle.Gate.WaitAsync();
        try
        {
            // A reload may have replaced the pair while confirmation was pending.
            if (IsTransitioning || !CanMonitorTun(watchdog))
            {
                return;
            }
            if (TunInterfaceProbe.IsUp(TunInterfaceProbe.GetActiveTunDeviceName(), fresh: true))
            {
                return;
            }

            var uptime = DateTime.UtcNow - _startedAtUtc;
            Logging.SaveLog($"{_tag}: managed TUN adapter disappeared after {uptime.TotalSeconds:F1}s; stopping the pair");
            V2FluxDiagnosticRecorder.Record("tun-lost", $"TUN disappeared after {uptime.TotalSeconds:F1}s");
            var killSwitchEnabled = V2FluxHost.Guard.KillSwitchEnabled;
            try
            {
                LastError = "tun-lost";
                await V2FluxHost.Plan.OnCoreFailedAsync("tun-lost");
            }
            finally
            {
                await StopPairAsync();
            }
            tunLostMsg = killSwitchEnabled
                ? "TUN-интерфейс пропал при живых ядрах. Подключение остановлено; проверьте статус Kill Switch и запустите профиль снова."
                : "Ошибка: TUN-интерфейс потерян! VPN остановлен, трафик сейчас идёт DIRECT. Проверьте Wintun и перезапустите профиль.";
            notifyDirect = !killSwitchEnabled;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            _lifecycle.Gate.Release();
        }
        if (tunLostMsg is not null)
        {
            await UpdateFunc(true, tunLostMsg);
            if (notifyDirect) NoticeManager.Instance.Enqueue(tunLostMsg);
        }
    }

    internal static Task<(bool Success, string? Message)> ValidateConfigAsync(
        ECoreType coreType, string configFile, CoreInfo? info, CancellationToken token)
        => CoreConfigValidator.ValidateConfigAsync(coreType, configFile, info, token);

    public async Task<ProcessService?> LoadCoreConfigSpeedtest(List<ServerTestItem> selecteds)
    {
        var coreType = selecteds.FirstOrDefault()?.CoreType == ECoreType.sing_box ? ECoreType.sing_box : ECoreType.Xray;
        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        var configPath = coreType == ECoreType.Xray ? null : Utils.GetBinConfigPath(fileName);
        // v2Flux: batched Xray speedtest config for managed profiles (in-memory via stdin:).
        if (V2FluxManagedSpeedtest.TryPrepareBatch(selecteds, configPath, out var managedResult))
        {
            await UpdateFunc(false, managedResult.Msg);
            return managedResult.Success == true
                ? await RunProcess(CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray), "stdin:", true, false,
                    stdinConfigContent: managedResult.Data?.ToString())
                : null;
        }
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(_config, configPath, selecteds, coreType);
        await UpdateFunc(false, result.Msg);
        if (result.Success != true)
        {
            return null;
        }

        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        await UpdateFunc(false, configPath ?? "stdin:");

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return coreType == ECoreType.Xray
            ? await RunProcess(coreInfo, "stdin:", true, false, stdinConfigContent: result.Data?.ToString())
            : await RunProcess(coreInfo, fileName, true, false);
    }

    public async Task<ProcessService?> LoadCoreConfigSpeedtest(ServerTestItem testItem)
    {
        var node = await ConfigDbQuery.GetProfileItem(testItem.IndexId);
        if (node is null)
        {
            return null;
        }

        var fileName = string.Format(Global.CoreSpeedtestConfigFileName, Utils.GetGuid(false));
        // v2Flux: single Xray speedtest config for managed profiles (in-memory via stdin:).
        if (V2FluxManagedSpeedtest.TryPrepareSingle(node, testItem, null, out var managedJson))
        {
            return await RunProcess(CoreInfoManager.Instance.GetCoreInfo(ECoreType.Xray), "stdin:", true, false,
                stdinConfigContent: managedJson);
        }
        var (context, _) = await CoreConfigContextBuilder.Build(_config, node);
        var coreType = context.RunCoreType;
        var configPath = coreType == ECoreType.Xray ? null : Utils.GetBinConfigPath(fileName);
        var result = await CoreConfigHandler.GenerateClientSpeedtestConfig(_config, context, testItem, configPath);
        if (result.Success != true)
        {
            return null;
        }

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(coreType);
        return coreType == ECoreType.Xray
            ? await RunProcess(coreInfo, "stdin:", true, false, stdinConfigContent: result.Data?.ToString())
            : await RunProcess(coreInfo, fileName, true, false);
    }

    private string LaunchFailure => _stopper.HasPending ? "stop-failed" : "start-failed";
    private readonly CoreProcessStopper _stopper = new(process => process.StopAsync());

    public Task CoreStop() => StopAndConfirmAsync();

    internal async Task<bool> StopAndConfirmAsync()
    {
        var turn = _lifecycle.QueueStopAsync();
        NotifyRuntimeChanged();
        await turn;
        LastError = null;
        try
        {
            return await StopPairAsync();
        }
        catch (Exception ex)
        {
            LastError = "stop-failed";
            Logging.SaveLog(_tag, ex);
            return false;
        }
        finally
        {
            _lifecycle.FinishStop();
            NotifyRuntimeChanged();
        }
    }

    // Only the owner of the lifecycle gate may stop a pair. This internal
    // stop deliberately does not invalidate the generation being loaded.
    private async Task<bool> StopPairAsync()
    {
        StopTunWatchdog();
        var main = _processService;
        var pre = _processPreService;
        UnsubscribeExits();
        _processService = _processPreService = null;
        Volatile.Write(ref _runningProfileId, null);

        if (_linuxSudo)
        {
            _linuxSudo = false;
            try
            {
                await CoreAdminManager.Instance.KillProcessAsLinuxSudo();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        }

        var ports = new[]
            {
                V2FluxHost.Plan.RunningBridgePort,
                V2FluxHost.Plan.RunningProtectPort,
                V2FluxHost.Plan.ClashControllerPort,
            }
            .Where(p => p is > 0)
            .Select(p => p!.Value)
            .Distinct()
            .ToArray();
        // Stopping the two processes is independent; do it concurrently so a
        // slow exit does not add to every reload.
        var stopped = await _stopper.StopPairAsync(main, pre);
        if (!stopped)
        {
            LastError = "stop-failed";
            Logging.SaveLog($"{_tag}: one or more core processes could not be confirmed stopped");
        }
        if (ports.Length > 0 && !await Utils.WaitForPortsFreeAsync(ports, TimeSpan.FromSeconds(5)))
        {
            var busy = ports.Where(Utils.IsPortInUse).ToArray();
            Logging.SaveLog($"{_tag}: ports still busy after stopping the pair: {string.Join(",", busy)}");
        }
        IsManagedCoreRunning = false;
        _runningPairUsesTun = false;
        _runningMainConfigContent = null;
        _transitionGuardPending = false;
        TunInterfaceProbe.ResetActiveTunDeviceName();
        AppManager.Instance.RunningCoreType = default;
        CoreConfigCandidate.DeleteRuntimeFile(Utils.GetBinConfigPath(Global.CoreConfigFileName));
        CoreConfigCandidate.DeleteRuntimeFile(Utils.GetBinConfigPath(Global.CorePreConfigFileName));
        if (stopped) await V2FluxHost.Plan.OnCoreStoppedAsync();
        else await V2FluxHost.Plan.OnCoreFailedAsync("stop-failed");
        NotifyRuntimeChanged();
        return stopped;
    }

    private volatile CoreExitSubscription? _exits;

    private void SubscribeExits()
    {
        _exits = new CoreExitSubscription(_processService!, _processPreService,
            (process, subscription) => _ = HandleUnexpectedExitAsync(process, subscription));
    }

    private void UnsubscribeExits()
    {
        var old = _exits;
        _exits = null;
        old?.Dispose();
    }

    private async Task HandleUnexpectedExitAsync(ProcessService process, CoreExitSubscription subscription)
    {
        var exitedAt = DateTime.UtcNow;
        // Bound the debounce for a concurrent stop/reload; the direct route
        // can return as soon as the TUN core dies.
        await Task.Delay(100);
        if (_lifecycle.ShuttingDown || _exits != subscription)
        {
            return;
        }

        await _lifecycle.Gate.WaitAsync();
        var shouldStop = false;
        string? uiMessage = null;
        var notifyDirect = false;
        try
        {
            if (IsTransitioning || !IsCurrentExit())
            {
                return;
            }
            shouldStop = true;
            LastError = "core-exit";
            var stableFor = exitedAt - _startedAtUtc;
            var role = ReferenceEquals(process, _processPreService) ? "pre-core" : "main-core";
            var unstable = stableFor < TimeSpan.FromSeconds(5);
            var exitCode = process.ExitCode;
            var recentOutput = process.GetRecentOutput();
            // The OS egress guard is a v2Flux feature: it must not block the
            // machine because an ordinary (non-managed) profile crashed.
            var managedTunPair = IsManagedCoreRunning && _runningPairUsesTun;
            // Arm (for stable crashes only) before awaiting any UI notification.
            // TUN OFF updates the setting before it can enqueue CoreStop.
            if (!IsCurrentExit() || TunIsBeingDisabled())
            {
                return;
            }
            await V2FluxHost.Plan.OnCoreFailedAsync(unstable
                ? "unstable-start"
                : managedTunPair ? "unexpected-core-exit" : "unexpected-core-exit-non-managed");
            if (!IsCurrentExit() || TunIsBeingDisabled())
            {
                return;
            }
            if (unstable)
            {
                Logging.SaveLog($"{_tag}: {role} exited {stableFor.TotalSeconds:F1}s after start (pid={process.Id}, exitCode={exitCode?.ToString() ?? "unknown"}); unstable start; recent output:\n{recentOutput}");
                uiMessage = "Ядро v2Flux не смогло стабильно запуститься. Проверьте правила и конфигурацию; блокировка сети не включается.";
            }
            else
            {
                Logging.SaveLog($"{_tag}: unexpected {role} exit after {stableFor.TotalSeconds:F0}s (pid={process.Id}, exitCode={exitCode?.ToString() ?? "unknown"}); stopping both cores (fail-closed); recent output:\n{recentOutput}");
                var ksEnabled = managedTunPair && V2FluxHost.Guard.KillSwitchEnabled;
                uiMessage = ksEnabled
                    ? "Ядро v2Flux остановилось неожиданно. Подключение остановлено; проверьте статус Kill Switch."
                    : "Ошибка: ядро v2Flux остановилось! VPN отключён, трафик сейчас идёт DIRECT. Проверьте подключение и перезапустите профиль.";
                notifyDirect = !ksEnabled;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
        finally
        {
            try
            {
                if (shouldStop && IsCurrentExit()) await StopPairAsync();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
            finally
            {
                _lifecycle.Gate.Release();
            }
        }
        // Notify UI strictly after StopPairAsync() and releasing _lifecycle.Gate.
        if (uiMessage is not null)
        {
            await UpdateFunc(true, uiMessage);
            if (notifyDirect) NoticeManager.Instance.Enqueue(uiMessage);
        }

        bool IsCurrentExit() => !_lifecycle.ShuttingDown && _exits == subscription &&
            (ReferenceEquals(process, _processService) || ReferenceEquals(process, _processPreService));
        bool TunIsBeingDisabled() => _runningPairUsesTun && _config?.TunModeItem?.EnableTun == false;
    }

    #region Private

    private async Task<bool> CoreStart(CoreConfigContext context, CancellationToken token, string? inMemoryConfig = null)
    {
        var node = context.Node;
        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(context.RunCoreType);

        var displayLog = node.ConfigType != EConfigType.Custom || node.DisplayLog;
        var useStdin = !string.IsNullOrEmpty(inMemoryConfig)
            && context.RunCoreType == ECoreType.Xray
            && !ShouldRunAsSudo(context.IsTunEnabled, context.RunCoreType, Utils.IsNonWindows());
        var proc = await RunProcess(
            coreInfo,
            useStdin ? "stdin:" : Global.CoreConfigFileName,
            displayLog,
            true,
            context.IsTunEnabled,
            token,
            stdinConfigContent: useStdin ? inMemoryConfig : null);
        if (proc is null)
        {
            return false;
        }
        _processService = proc;
        return true;
    }

    private async Task<bool> CoreStartPreService(CoreConfigContext? preContext, CancellationToken token)
    {
        if (preContext is null)
        {
            return true;
        }

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo(preContext.RunCoreType);
        var proc = await RunProcess(coreInfo, Global.CorePreConfigFileName, true, true, preContext.IsTunEnabled, token);
        if (proc is null)
        {
            return false;
        }

        _processPreService = proc;
        return true;
    }

    private async Task UpdateFunc(bool notify, string msg)
    {
        if (_updateFunc is not null) await _updateFunc(notify, msg);
    }

    /// <summary>
    /// Stops core processes that were left behind by a previous run/crash and
    /// still point to our bundled xray/mihomo binaries. Foreign processes are
    /// never killed: they only produce a clear "port is busy" error.
    /// </summary>
    private async Task CleanupOrphanedCoresAsync(bool includeMihomo)
    {
        try
        {
            var names = includeMihomo ? new[] { "xray", "mihomo" } : new[] { "xray" };
            var dirs = new List<string>();
            foreach (var name in names)
            {
                var coreType = name == "xray" ? ECoreType.Xray : ECoreType.mihomo;
                var exe = Utils.GetBinPath(Utils.GetExeName(name), coreType.ToString());
                var dir = Path.GetDirectoryName(exe);
                if (!string.IsNullOrWhiteSpace(dir)) dirs.Add(dir);
            }
            if (dirs.Count == 0)
            {
                return;
            }
            var ownIds = new HashSet<int> { Environment.ProcessId };
            if (_processService is { HasExited: false } p1) ownIds.Add(p1.Id);
            if (_processPreService is { HasExited: false } p2) ownIds.Add(p2.Id);
            foreach (var name in names)
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    try
                    {
                        if (ownIds.Contains(process.Id))
                        {
                            continue;
                        }
                        var processName = process.ProcessName;
                        string? path = null;
                        try { path = process.MainModule?.FileName; } catch { }
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }
                        if (!dirs.Any(dir => path.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                             || path.StartsWith(dir + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }
                        Logging.SaveLog($"{_tag}: killing orphaned {processName} process {process.Id}");
                        ownIds.Add(process.Id);
                        try
                        {
                            process.Kill(entireProcessTree: true);
                            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            await process.WaitForExitAsync(cts.Token);
                        }
                        catch (Exception ex)
                        {
                            Logging.SaveLog($"{_tag}: could not stop orphaned {processName} {process.Id}: {ex.GetType().Name}");
                        }
                    }
                    catch
                    {
                        // Access denied for another user's process: ignore, the
                        // port preflight will report a clear error if it matters.
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: orphan cleanup failed: {ex.GetType().Name}");
        }
    }

    #endregion Private

    #region Process

    /// <summary>
    ///     Decides whether a core launch must be elevated on non-Windows platforms.
    ///     The TUN state comes from the immutable <see cref="CoreConfigContext" /> snapshot that
    ///     generated the config, never from the live mutable config: the generated config and the
    ///     launch mode must always agree, even if TUN is toggled while a reload is in flight.
    /// </summary>
    public static bool ShouldRunAsSudo(bool isTunLaunch, ECoreType? coreType, bool isNonWindows)
    {
        return isTunLaunch
            && coreType is ECoreType.sing_box or ECoreType.mihomo or ECoreType.Xray
            && isNonWindows;
    }

    private async Task<ProcessService?> RunProcess(CoreInfo? coreInfo, string configPath, bool displayLog, bool mayNeedSudo, bool isTunLaunch = false, CancellationToken token = default, string? stdinConfigContent = null)
    {
        token.ThrowIfCancellationRequested();
        var fileName = CoreInfoManager.Instance.GetCoreExecFile(coreInfo, out var msg);
        if (fileName.IsNullOrEmpty())
        {
            await UpdateFunc(mayNeedSudo, msg);
            return null;
        }

        try
        {
            if (mayNeedSudo
                && ShouldRunAsSudo(isTunLaunch, coreInfo.CoreType, Utils.IsNonWindows()))
            {
                _linuxSudo = true;
                await CoreAdminManager.Instance.Init(_config, _updateFunc);
                lock (_lifecycle.RequestLock)
                {
                    token.ThrowIfCancellationRequested();
                }
                return await CoreAdminManager.Instance.RunProcessAsLinuxSudo(fileName, coreInfo, configPath);
            }

            return await RunProcessNormal(fileName, coreInfo, configPath, displayLog, token, stdinConfigContent);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logging.SaveLog(_tag, ex);
            await UpdateFunc(mayNeedSudo, ex.Message);
            return null;
        }
    }

    private async Task<ProcessService?> RunProcessNormal(string fileName, CoreInfo? coreInfo, string configPath, bool displayLog, CancellationToken token, string? stdinConfigContent = null)
    {
        var isStdin = string.Equals(configPath, "stdin:", StringComparison.Ordinal);
        var formattedConfigArg = isStdin
            ? "stdin:"
            : (coreInfo.AbsolutePath ? Utils.GetBinConfigPath(configPath).AppendQuotes() : configPath);

        var environmentVars = new Dictionary<string, string>();
        foreach (var kv in coreInfo.Environment)
        {
            environmentVars[kv.Key] = string.Format(kv.Value, formattedConfigArg);
        }

        var procService = new ProcessService(
            fileName: fileName,
            arguments: string.Format(coreInfo.Arguments, formattedConfigArg),
            workingDirectory: Utils.GetBinConfigPath(),
            displayLog: displayLog,
            redirectInput: isStdin,
            environmentVars: environmentVars,
            updateFunc: _updateFunc
        );

        try
        {
            token.ThrowIfCancellationRequested();
            // Launch and stdin: writing stay outside RequestLock so a slow antivirus
            // scan or full pipe cannot stall all lifecycle requests.
            var launch = isStdin
                ? procService.StartAsync(stdinConfigContent, closeStdinAfterWrite: true, cancellationToken: token)
                : procService.StartAsync(cancellationToken: token);
            await launch;
            await Task.Delay(30, token);
            if (procService.HasExited)
            {
                Logging.SaveLog($"{_tag}: {coreInfo?.CoreType} exited during startup (pid={procService.Id}, exitCode={procService.ExitCode?.ToString() ?? "unknown"}); recent output:\n{procService.GetRecentOutput()}");
                throw new InvalidOperationException(ResUI.FailedToRunCore);
            }
            AddProcessJob(procService.Handle);
            Logging.SaveLog($"{_tag}: {coreInfo?.CoreType} started, pid={procService.Id}");
            return procService;
        }
        catch
        {
            await _stopper.StopAsync(procService);
            throw;
        }
    }

    private readonly object _jobLock = new();

    private void AddProcessJob(nint processHandle)
    {
        if (!Utils.IsWindows())
        {
            return;
        }
        // On Windows Xray and Mihomo start in parallel, so this method is
        // called concurrently. Creating the job outside a lock could create two
        // job objects: the losing object becomes unreachable, its finalizer
        // closes the handle, and KILL_ON_JOB_CLOSE terminates the core assigned
        // to it a few seconds after a successful start. That was the random
        // "unexpected main-core exit after 8s" (no core stderr). Keep exactly
        // one job object for the lifetime of the manager.
        lock (_jobLock)
        {
            try
            {
                _processJob ??= new WindowsJobService();
                _processJob.AddProcess(processHandle);
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"{_tag}: could not assign core process to Windows job: {ex.GetType().Name}");
            }
        }
    }

    #endregion Process
}
