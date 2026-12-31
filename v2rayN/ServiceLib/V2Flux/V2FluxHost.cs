#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>
/// Static registry for the v2Flux implementation. UI projects register the
/// real host at startup; tests and headless hosts keep the no-op default.
/// </summary>
public static class V2FluxHost
{
    private static volatile IV2FluxHost _current = new NoopHost();

    public static IV2FluxHost Current
    {
        get => _current;
        set => _current = value ?? new NoopHost();
    }

    public static IV2FluxGuardHost Guard => Current;
    public static IV2FluxPlanHost Plan => Current;
    public static IV2FluxConfigViewHost ConfigView => Current;
    public static IV2FluxUiHost Ui => Current;

    public static event Action? GuardChanged;

    public static void NotifyGuardChanged() => GuardChanged?.Invoke();

    public static void Reset() => _current = new NoopHost();

    private sealed class NoopHost : IV2FluxHost
    {
        public bool IsEnabled => false;
        public bool KillSwitchEnabled => false;
        public bool AntiBypassEnabled => false;
        public string? ClashControllerSecret => null;
        public int? ClashControllerPort => null;
        public int? RunningBridgePort => null;
        public int? RunningProtectPort => null;
        public bool IsTunOnlyMode => false;
        public bool CanStartTun => false;
        public bool IsHardKillSwitchArmed => false;
        public bool IsAntiBypassArmed => false;
        public string? EgressGuardStatus => null;
        public string DisplayVersion => Utils.GetDisplayVersion();
        public string UpdateVersion => Utils.GetVersionInfoFull();

        public Task OnCoreStartedAsync(CoreConfigContext? managedPreContext) => Task.CompletedTask;
        public Task OnCoreStoppedAsync() => Task.CompletedTask;
        public Task OnCoreFailedAsync(string reason) => Task.CompletedTask;
        public bool IsRunningTunCompatible(CoreConfigContext? preContext) => false;
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
        public Task<RetResult> TryHotReloadConfigAsync()
            => Task.FromResult(new RetResult(false, "v2Flux host is not registered.", null));
        public Task<RetResult> DisarmHardKillSwitchAsync() => Task.FromResult(new RetResult(true, "no host", null));
        public Task<RetResult> ArmTransitionGuardAsync() => Task.FromResult(new RetResult(true, "no host", null));
        public Task RecoverEgressGuardAsync() => Task.CompletedTask;
        public Task OnAppClosingAsync() => Task.CompletedTask;
        public Task<RetResult> SetKillSwitchAsync(bool enabled) => Task.FromResult(new RetResult(true, null, null));
        public Task<RetResult> ExportDiagnosticLogAsync()
            => Task.FromResult(new RetResult(false, "v2Flux host is not registered.", null));

        public bool IsV2Flux(ProfileItem node) => false;

        public Task<SubscriptionMode?> AskSubscriptionModeAsync(IReadOnlyList<string> urls)
            => Task.FromResult<SubscriptionMode?>(null);

        public ProfileItem? CreateTunPreCore(ProfileItem node, Config config) => null;

        public RetResult GenerateAdaptedXrayConfig(ProfileItem node, string fileName)
            => new(false, "v2Flux host is not registered.", null);

        public RetResult GenerateMihomoConfig(CoreConfigContext preContext, string fileName)
            => new(false, "v2Flux host is not registered.", null);

        public string? BuildPreviewMihomoConfig(string? userRulesText) => null;

        public string? BuildPreviewMihomoConfig(ProfileItem node, string? userRulesText = null, string? globalRulesText = null) => null;

        public LoadedCoreConfig? GetLoadedMihomoConfig() => null;
        public LoadedCoreConfig? GetLoadedXrayConfig() => null;
        public ActiveProfileRulesSnapshot? GetActiveProfileRules(ProfileItem? fallbackProfile = null) => null;
        public string? GetRunningMihomoYaml() => null;
        public void OnHotSwitchRolledBack() { }
        public Task<bool> SetFindProcessModeAsync(string mode) => Task.FromResult(false);
        public bool IsCandidateRedundant(ProfileItem preNode) => false;
        public void DiscardCandidate(ProfileItem preNode) { }
    }
}
