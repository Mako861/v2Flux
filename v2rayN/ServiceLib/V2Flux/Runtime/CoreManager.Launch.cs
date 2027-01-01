#nullable enable
using ServiceLib.V2Flux.Runtime;

namespace ServiceLib.Manager;

public partial class CoreManager
{
    private bool _transitionGuardPending;
    private CoreConfigContext? _runningMainContext;

    // All mutable state here belongs to one turn in CoreLifecycle.
    private sealed class Launch(CoreConfigContext main, CoreConfigContext? pre, CoreLifecycle.Load load, Config? config) : IDisposable
    {
        internal CoreConfigContext Main => main;
        internal CoreConfigContext? Pre => pre;
        internal CoreLifecycle.Load Load => load;
        internal CancellationToken Token => load.Token;
        internal bool Managed { get; } = ManagedProfilePolicy.IsManagedProfile(main.Node);
        internal bool UsesTun { get; } = main.IsTunEnabled || pre?.IsTunEnabled == true;
        internal bool TunDisabled => UsesTun && config?.TunModeItem?.EnableTun == false;
        internal Stopwatch Watch { get; } = Stopwatch.StartNew();
        internal CoreConfigCandidate Files { get; } = new(main, pre);
        internal bool ReplacingPair { get; set; }

        internal void Check()
        {
            Token.ThrowIfCancellationRequested();
            if (TunDisabled)
            {
                throw new OperationCanceledException();
            }
        }

        public void Dispose() => Files.Dispose();
    }

    private async Task<bool> CanSkipReloadAsync(ProfileItem candidate, CancellationToken token)
    {
        var host = V2FluxHost.Plan;
        if (!host.IsCandidateRedundant(candidate))
        {
            return false;
        }
        var ready = IsTunInterfacePresent && host.RunningBridgePort is int port && port > 0
            && await CoreReadiness.WaitForProxyPort(null, managed: true, token, port)
            && await host.VerifyRulesAsync(null, token) && IsCorePairAlive;
        _tunWatchdog?.RequestPortCheck();
        if (!ready) Logging.SaveLog($"{_tag}: identical plan but live checks failed, reapplying");
        return ready;
    }

    private async Task<bool> RunLaunchAsync(Launch launch, string? profileId, bool allowHotSwitch,
        bool showHotSwitchError, bool allowPortRetry)
    {
        try
        {
            launch.Check();
            var pre = launch.Pre;
            if (launch.Managed && (!V2FluxHost.Current.IsEnabled || !V2FluxHost.Current.CanStartTun ||
                pre is not { IsTunEnabled: true, RunCoreType: ECoreType.mihomo }))
            {
                await UpdateFunc(true, "A managed v2Flux profile requires the v2Flux TUN host and a Mihomo pre-core.");
                return false;
            }

            var error = await launch.Files.PrepareAsync(launch.Token, launch.Check, skipExternalValidation: !IsCorePairAlive);
            if (error is not null)
            {
                await UpdateFunc(true, error);
                return false;
            }

            var hotSwitch = allowHotSwitch && !_stopper.HasPending && launch.Managed && IsManagedCoreRunning && _runningPairUsesTun
                && IsCorePairAlive && V2FluxHost.Plan.IsRunningTunCompatible(pre);
            if (hotSwitch && await CanSkipReloadAsync(pre!.Node, launch.Token))
            {
                launch.Check();
                Logging.SaveLog($"{_tag}: reload skipped: running pair already matches the requested configuration");
                V2FluxHost.Plan.DiscardCandidate(pre.Node);
                return true;
            }

            // Complete both backups before touching the guard or running pair.
            launch.Files.Backup();
            launch.Check();
            var ready = hotSwitch
                ? await SwitchProfileAsync(launch, showHotSwitchError, allowPortRetry)
                : await StartFullPairAsync(launch);
            if (!ready)
            {
                return false;
            }

            await PublishLaunchAsync(launch, profileId, hotSwitch);
            return true;
        }
        finally
        {
            if (launch.ReplacingPair)
            {
                await StopPairAsync();
                if (launch.TunDisabled)
                {
                    try { await V2FluxHost.Guard.DisarmHardKillSwitchAsync(); }
                    catch (Exception ex) { Logging.SaveLog(_tag, ex); }
                    _transitionGuardPending = false;
                }
                else if (!launch.Token.IsCancellationRequested)
                {
                    await V2FluxHost.Plan.OnCoreFailedAsync("start-failed");
                    _transitionGuardPending = false;
                }
            }
            else if (_transitionGuardPending && !IsCorePairAlive)
            {
                if (launch.TunDisabled)
                {
                    try { await V2FluxHost.Guard.DisarmHardKillSwitchAsync(); }
                    catch (Exception ex) { Logging.SaveLog(_tag, ex); }
                    _transitionGuardPending = false;
                }
                else if (!launch.Token.IsCancellationRequested)
                {
                    await V2FluxHost.Plan.OnCoreFailedAsync("start-failed");
                    _transitionGuardPending = false;
                }
            }
            else
            {
                // Catch an exit during subscription or during a rejected reload.
                var exited = _processPreService is { HasExited: true } ? _processPreService
                    : _processService is { HasExited: true } ? _processService : null;
                if (exited is not null) _exits?.Report(exited);
            }
        }
    }

    private async Task PublishLaunchAsync(Launch launch, string? profileId, bool hotSwitch)
    {
        var host = V2FluxHost.Plan;
        var managedPre = launch.Managed ? launch.Pre : null;
        launch.Load.Publish(() =>
        {
            launch.Check();
            if (_processService is not { HasExited: false } ||
                (launch.Pre is not null && _processPreService is not { HasExited: false }))
                throw new InvalidOperationException("Core exited before publication.");

            host.PublishStartedPlan(managedPre);
            AppManager.Instance.RunningCoreType = launch.Pre?.RunCoreType ?? launch.Main.RunCoreType;
            IsManagedCoreRunning = launch.Managed;
            _runningPairUsesTun = launch.UsesTun;
            _runningMainContext = launch.Main;
            _runningMainConfigContent = launch.Files.MainConfigContent;
            _startedAtUtc = DateTime.UtcNow;
            SubscribeExits();
            if (launch.Managed && launch.UsesTun) StartTunWatchdog();
            Volatile.Write(ref _runningProfileId, profileId ?? launch.Main.Node.IndexId);
            launch.Files.Commit();
            if (launch.Managed)
            {
                // Mihomo has already loaded its config into RAM; remove the runtime YAML copy from disk.
                launch.Files.DeletePreFileIfExists();
            }
            launch.ReplacingPair = false;
            _transitionGuardPending = false;
        });

        // Once committed, a later request owns the next transition. A failed
        // notification must not roll the files back under the running pair.
        try
        {
            await host.AfterCoreStartedAsync(managedPre);
            if (launch.Token.IsCancellationRequested)
            {
                return;
            }
            if (hotSwitch)
                await UpdateFunc(false, "Конфигурация Xray переключена. Mihomo и TUN продолжают работать.");
            await UpdateFunc(true, launch.Main.Node.GetSummary());
            Logging.SaveLog($"{_tag}: startup total {launch.Watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: post-start callback failed: {ex.GetType().Name}");
        }
    }

    private async Task InstallCandidateAsync(Launch launch, bool skipPreFile = false)
    {
        launch.Check();
        launch.Files.Install(installPreFile: !skipPreFile);
        await UpdateFunc(false, launch.Main.Node.GetSummary());
        await UpdateFunc(false, Utils.GetRuntimeInfo());
        await UpdateFunc(false, string.Format(ResUI.StartService, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")));
        launch.Check();
    }

    private async Task ReportLaunchErrorAsync(string message)
    {
        await UpdateFunc(true, message);
        try { await V2FluxHost.Ui.ShowErrorAsync(message); }
        catch (Exception ex) { Logging.SaveLog(_tag, ex); }
    }
}
