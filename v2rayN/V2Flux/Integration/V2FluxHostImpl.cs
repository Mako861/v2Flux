using System.Net;
using System.Runtime.CompilerServices;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Handler.SysProxy;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using V2Flux.Diagnostics;
using V2Flux.KillSwitch;

[assembly: InternalsVisibleTo("V2Flux.Tests")]

namespace V2Flux.Integration;

public sealed class V2FluxHostImpl : IV2FluxHost
{
    private static readonly GuardCoordinator SharedGuard = new(EgressGuardFactory.Create(),
        static () => CoreManager.Instance.BeginShutdown(), ConfigTextHandler.SaveConfig);
    private readonly PlanStore _planStore;
    private readonly ConfigViewService _configView;
    private readonly ManagedPlanService _managedPlans;
    private readonly ManagedControllerService _managedController;
    private readonly GuardCoordinator _guard;
    private readonly NetworkInterfaceWatcher _networkWatcher;
    private readonly IV2FluxUiHost? _ui;

    public V2FluxHostImpl(PlanStore? planStore = null, IV2FluxUiHost? ui = null)
        : this(planStore ?? PlanStore.Instance, SharedGuard, ui)
    {
    }

    internal V2FluxHostImpl(PlanStore planStore, IEgressGuard guard, Action beginShutdown, Func<Task> saveConfig, IV2FluxUiHost? ui = null)
        : this(planStore, new GuardCoordinator(guard, beginShutdown, saveConfig), ui)
    {
    }

    private V2FluxHostImpl(PlanStore planStore, GuardCoordinator guard, IV2FluxUiHost? ui)
    {
        _planStore = planStore;
        _configView = new ConfigViewService(planStore);
        _managedPlans = new ManagedPlanService(planStore);
        _managedController = new ManagedControllerService(planStore);
        _guard = guard;
        _networkWatcher = new NetworkInterfaceWatcher(planStore);
        _ui = ui;
    }

    private static Config Config => ConfigTextHandler.Config;
    private static V2FluxItem Settings => Config.V2FluxItem ??= new();

    public bool IsEnabled => true;
    public bool KillSwitchEnabled => _guard.Enabled;
    public bool IsTunOnlyMode => Settings.TunOnly;
    public bool CanStartTun => Environment.IsPrivilegedProcess || AppManager.Instance.LinuxSudoPwd.IsNotEmpty();
    public string DisplayVersion => Utils.GetDisplayVersion();
    public string UpdateVersion => Utils.GetVersionInfoFull();
    public string? ClashControllerSecret
        => _planStore.TryGetRunning(out var state) ? state.ControllerSecret : null;
    public int? ClashControllerPort
        => _planStore.TryGetRunning(out var state) ? state.ControllerPort : null;
    public WebProxy? CreateRunningProxy()
    {
        if (!_planStore.TryGetRunning(out var state))
        {
            return null;
        }
        var plan = state.Plan;
        return new WebProxy($"socks5://127.0.0.1:{plan.BridgePort}")
        {
            Credentials = new NetworkCredential(plan.BridgeUser, plan.BridgePass)
        };
    }

    public Task<bool> VerifyRulesAsync(ProfileItem? preNode, CancellationToken token)
        => _managedController.VerifyRulesAsync(preNode, token);

    public string? GetPreparedValidationKey(ProfileItem? node)
        => _managedPlans.GetPreparedValidationKey(node);

    public int? RunningBridgePort
        => _planStore.TryGetRunning(out var state) ? state.Plan.BridgePort : null;
    public int? RunningProtectPort
        => _planStore.TryGetRunning(out var state) ? state.Plan.ProtectPort : null;
    public string? RunningDirectInterface
        => _planStore.TryGetRunning(out var state) ? state.Plan.DirectInterface : null;
    public int? LinuxEgressSocketMark
        => OperatingSystem.IsLinux() ? V2Flux.Core.LinuxEgress.SocketMark : null;
    public bool IsHardKillSwitchArmed => _guard.IsArmed;
    public bool GuardCleanupPending => _guard.CleanupPending;
    public string? EgressGuardStatus => _guard.Status;

    public bool IsV2Flux(ProfileItem node)
        => ManagedProfilePolicy.IsManagedProfile(node);

    public Task<SubscriptionMode?> AskSubscriptionModeAsync(IReadOnlyList<string> urls)
        => _ui?.AskSubscriptionModeAsync(urls)
            ?? Task.FromResult<SubscriptionMode?>(SubscriptionMode.V2RayN);

    public Task ShowErrorAsync(string message)
        => _ui?.ShowErrorAsync(message)
            ?? Task.CompletedTask;

    public Task OnCoreStartedAsync(CoreConfigContext? managedPreContext)
    {
        PublishStartedPlan(managedPreContext);
        return AfterCoreStartedAsync(managedPreContext);
    }

    public void PublishStartedPlan(CoreConfigContext? managedPreContext)
    {
        if (managedPreContext is not null) _managedPlans.PromoteStarted(managedPreContext.Node);
        _networkWatcher.UpdateActiveState();
    }

    public async Task AfterCoreStartedAsync(CoreConfigContext? managedPreContext)
    {
        // Both a restored tunnel and a deliberate switch to stock mode release the guard.
        await _guard.OnCoreStartedAsync();
        CoreManager.Instance.NotifyGuardChanged();
        if (managedPreContext is null || !IsTunOnlyMode)
        {
            return;
        }
        Config.SystemProxyItem ??= new();
        if (Config.SystemProxyItem.SysProxyType == ESysProxyType.ForcedClear)
        {
            return;
        }
        Config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedClear;
        await SysProxyHandler.UpdateSysProxy(Config, true);
        await ConfigTextHandler.SaveConfig();
    }

    public Task OnCoreStoppedAsync()
    {
        _managedPlans.ClearRunningController();
        _networkWatcher.UpdateActiveState();
        return _guard.OnCoreStoppedAsync();
    }

    public Task OnCoreFailedAsync(string reason)
        => _guard.OnCoreFailedAsync(reason, () =>
        {
            _managedPlans.ClearRunningController();
            _networkWatcher.UpdateActiveState();
        });

    public Task<RetResult> DisarmHardKillSwitchAsync() => ReportGuardChangeAsync(_guard.DisarmHardKillSwitchAsync());
    public Task<RetResult> ArmTransitionGuardAsync() => _guard.ArmTransitionGuardAsync();
    public async Task RecoverEgressGuardAsync()
    {
        try { await _guard.RecoverEgressGuardAsync(); }
        finally { CoreManager.Instance.NotifyGuardChanged(); }
    }
    public Task OnAppClosingAsync()
    {
        _networkWatcher.Dispose();
        return _guard.OnAppClosingAsync();
    }
    public Task<RetResult> SetKillSwitchAsync(bool enabled) => ReportGuardChangeAsync(_guard.SetKillSwitchAsync(enabled));

    private static async Task<RetResult> ReportGuardChangeAsync(Task<RetResult> change)
    {
        try { return await change; }
        finally { CoreManager.Instance.NotifyGuardChanged(); }
    }

    public Task<RetResult> ExportDiagnosticLogAsync() => DiagnosticLogService.ExportAsync();

    public ProfileItem? CreateTunPreCore(ProfileItem node, Config config)
        => _managedPlans.CreateTunPreCore(node, config);

    public RetResult GenerateAdaptedXrayConfig(ProfileItem node, string fileName)
        => _managedPlans.GenerateAdaptedXrayConfig(node, fileName);

    public RetResult GenerateMihomoConfig(CoreConfigContext preContext, string fileName)
        => _managedPlans.GenerateMihomoConfig(preContext, fileName);

    public bool IsCandidateRedundant(ProfileItem preNode) => _managedPlans.IsCandidateRedundant(preNode);

    public void DiscardCandidate(ProfileItem preNode) => _managedPlans.DiscardCandidate(preNode);

    public bool IsRunningTunCompatible(CoreConfigContext? preContext)
        => _managedController.IsRunningTunCompatible(preContext);

    public Task<RetResult> TryHotReloadConfigAsync() => _managedController.TryHotReloadConfigAsync();

    public string? GetRunningMihomoYaml() => _managedPlans.GetRunningMihomoYaml();

    public void OnHotSwitchRolledBack() => _managedPlans.OnHotSwitchRolledBack();

    public Task<bool> SetFindProcessModeAsync(string mode) => _managedController.SetFindProcessModeAsync(mode);

    public string? BuildPreviewMihomoConfig(string? userRulesText)
        => _configView.BuildPreviewMihomoConfig(userRulesText);

    public string? BuildPreviewMihomoConfig(ProfileItem node, string? userRulesText = null, string? globalRulesText = null)
        => _configView.BuildPreviewMihomoConfig(node, userRulesText, globalRulesText);

    public string? BuildPreviewMihomoConfig(string? userRulesText, string? globalRulesText)
        => _configView.BuildPreviewMihomoConfig(userRulesText, globalRulesText);

    public LoadedCoreConfig? GetLoadedMihomoConfig() => _configView.GetLoadedMihomoConfig();

    public LoadedCoreConfig? GetLoadedXrayConfig() => _configView.GetLoadedXrayConfig();

    public ActiveProfileRulesSnapshot? GetActiveProfileRules(ProfileItem? fallbackProfile = null)
        => _configView.GetActiveProfileRules(fallbackProfile);

}
