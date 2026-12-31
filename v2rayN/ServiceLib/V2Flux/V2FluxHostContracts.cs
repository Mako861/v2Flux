#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>
/// Egress guard (Kill Switch) contract used by status indicators and lifecycle controls.
/// </summary>
public interface IV2FluxGuardHost
{
    KillSwitchMode KillSwitchMode => KillSwitchEnabled
        ? KillSwitchMode.Strict
        : AntiBypassEnabled ? KillSwitchMode.TunnelOnly : KillSwitchMode.Off;

    bool KillSwitchEnabled { get; }

    bool AntiBypassEnabled => false;

    /// <summary>True when the OS-level egress guard (hard kill switch) is armed.</summary>
    bool IsHardKillSwitchArmed { get; }

    /// <summary>True when WFP/nftables is armed strictly to prevent TUN bypass during an active tunnel.</summary>
    bool IsAntiBypassArmed => false;

    bool GuardCleanupPending => false;

    /// <summary>Human-readable state of the OS egress guard, already sanitized.</summary>
    string? EgressGuardStatus { get; }

    Task<RetResult> SetKillSwitchModeAsync(KillSwitchMode mode)
        => SetKillSwitchAsync(mode == KillSwitchMode.Strict);

    Task<RetResult> SetKillSwitchAsync(bool enabled);

    Task<RetResult> SetAntiBypassAsync(bool enabled) => Task.FromResult(new RetResult(true, null, null));

    /// <summary>Re-applies firewall rules when options such as AllowLan change while armed.</summary>
    Task<RetResult> RefreshIfArmedAsync() => Task.FromResult(new RetResult(true, null, null));

    /// <summary>Disarms the OS egress guard immediately (button / app exit).</summary>
    Task<RetResult> DisarmHardKillSwitchAsync();

    /// <summary>
    /// Arms the hard egress guard for the duration of a planned pair/TUN
    /// transition (full reload), so the gap between stopping the old pair and
    /// starting the new one cannot send traffic directly. Returns success
    /// without arming when the guard is disabled (soft mode). On a successful
    /// start OnCoreStartedAsync clears the guard; on failure it is kept.
    /// </summary>
    Task<RetResult> ArmTransitionGuardAsync();

    /// <summary>Removes rules left by a previous crashed run; call once at startup.</summary>
    Task RecoverEgressGuardAsync();

    /// <summary>Called when the application is really exiting.</summary>
    Task OnAppClosingAsync();
}

/// <summary>
/// Managed profile, routing plan, and Mihomo controller contract.
/// </summary>
public interface IV2FluxPlanHost
{
    /// <summary>
    /// Random per-run secret for the Mihomo controller API. Null when no managed
    /// plan is active. Never log or export this value.
    /// </summary>
    string? ClashControllerSecret { get; }

    /// <summary>Controller port of the current managed plan, or null for stock cores.</summary>
    int? ClashControllerPort { get; }

    /// <summary>Bridge port of the currently running managed plan (for hot-switch rollback).</summary>
    int? RunningBridgePort { get; }

    /// <summary>Protect-listener port of the currently running managed plan.</summary>
    int? RunningProtectPort { get; }

    /// <summary>Physical direct egress interface of the running managed plan, if active.</summary>
    string? RunningDirectInterface => null;

    /// <summary>Linux fwmark used for direct egress exemptions, or null on non-Linux platforms.</summary>
    int? LinuxEgressSocketMark => null;

    // Only the published managed pair can serve application downloads.
    WebProxy? CreateRunningProxy() => null;

    // Null selects the published plan (rollback or redundant reload).
    Task<bool> VerifyRulesAsync(ProfileItem? preNode, CancellationToken token) => Task.FromResult(false);

    /// <summary>
    /// Returns a stable semantic cache key for a prepared managed config so
    /// config validation (mihomo -t / xray -test) can skip re-running when only
    /// per-start random bridge credentials or controller secrets changed.
    /// </summary>
    string? GetPreparedValidationKey(ProfileItem? node) => null;

    /// <summary>Publishes the prepared plan for the started managed pre-core, if any.</summary>
    Task OnCoreStartedAsync(CoreConfigContext? managedPreContext);

    // Split publication from asynchronous guard/proxy work. Existing hosts can
    // keep the single callback when they do not own a prepared routing plan.
    void PublishStartedPlan(CoreConfigContext? managedPreContext) { }
    Task AfterCoreStartedAsync(CoreConfigContext? managedPreContext) => OnCoreStartedAsync(managedPreContext);

    Task OnCoreStoppedAsync();

    /// <summary>
    /// Called when a running core fails unexpectedly or startup fails. Intended
    /// for fail-closed handling (stop both cores, arm the egress guard). The
    /// reason must already be sanitized by the caller.
    /// </summary>
    Task OnCoreFailedAsync(string reason);

    /// <summary>True when the profile belongs to a v2Flux subscription.</summary>
    bool IsV2Flux(ProfileItem node);

    /// <summary>
    /// Creates the synthetic pre-core profile that runs Mihomo TUN. Returns
    /// null for profiles that must keep the stock behavior.
    /// </summary>
    ProfileItem? CreateTunPreCore(ProfileItem node, Config config);

    /// <summary>
    /// Returns the adapted Xray configuration in RetResult.Data. The caller writes
    /// it to <paramref name="fileName"/> after checking success.
    /// </summary>
    RetResult GenerateAdaptedXrayConfig(ProfileItem node, string fileName);

    /// <summary>
    /// Returns the Mihomo configuration in RetResult.Data. The caller writes it to
    /// <paramref name="fileName"/>.
    /// </summary>
    RetResult GenerateMihomoConfig(CoreConfigContext preContext, string fileName);

    /// <summary>
    /// True when the prepared candidate plan is semantically identical to the
    /// currently running managed pair (same profile, rules, mode, TUN, user and
    /// global rules). Such a reload must not restart or hot-switch anything.
    /// </summary>
    bool IsCandidateRedundant(ProfileItem preNode);

    /// <summary>Removes the prepared candidate plan without touching the running pair.</summary>
    void DiscardCandidate(ProfileItem preNode);

    /// <summary>
    /// True when a managed Mihomo+TUN pair is running and its TUN settings
    /// match the candidate context, so the profile can be switched by
    /// restarting Xray only and hot-reloading Mihomo in place.
    /// </summary>
    bool IsRunningTunCompatible(CoreConfigContext? preContext);

    /// <summary>
    /// Tries to apply changed rules / routing mode to the running Mihomo
    /// instance without restarting the cores or recreating the TUN adapter.
    /// Returns failure when no managed plan is running or TUN settings changed;
    /// callers then fall back to a full core reload.
    /// </summary>
    Task<RetResult> TryHotReloadConfigAsync();

    /// <summary>
    /// Raw YAML of the currently running Mihomo configuration for in-memory
    /// rollback of a failed profile hot-switch. Secrets are NOT masked: never
    /// display, log or export this value. Null when no managed pair is running.
    /// </summary>
    string? GetRunningMihomoYaml();

    /// <summary>
    /// Called after a failed profile hot-switch was rolled back to the old pair;
    /// updates the "loaded at" metadata so the UI does not show stale load times.
    /// </summary>
    void OnHotSwitchRolledBack();

    /// <summary>
    /// Dynamically updates Mihomo's runtime find-process-mode via PATCH /configs
    /// (allowed values: "strict", "always", "off"). Returns false when no managed
    /// pair is running or the controller call fails.
    /// </summary>
    Task<bool> SetFindProcessModeAsync(string mode);
}

public sealed record SubscriptionRuleEntry(
    int Order,
    string Section,
    string Type,
    string Value,
    string Policy,
    string Flags,
    bool IsMarker);

public sealed record ActiveProfileRulesSnapshot(
    string ProfileName,
    bool FromRunningPlan,
    bool Incomplete,
    IReadOnlyList<SubscriptionRuleEntry> Rules,
    IReadOnlyList<string> Skipped,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Read-only configuration preview, loaded config snapshots, and diagnostic export contract.
/// </summary>
public interface IV2FluxConfigViewHost
{
    /// <summary>
    /// Returns a preview of the Mihomo configuration for the currently running
    /// plan, using the supplied user rules text. Null when no plan is active.
    /// </summary>
    string? BuildPreviewMihomoConfig(string? userRulesText);

    string? BuildPreviewMihomoConfig(string? userRulesText, string? globalRulesText)
        => globalRulesText is null ? BuildPreviewMihomoConfig(userRulesText) : null;

    /// <summary>
    /// Returns a pre-start preview of the Mihomo configuration for the supplied
    /// managed profile. The source is converted in memory without creating a
    /// plan, binding ports, writing archive/runtime files or touching a running
    /// pair; ports and bridge/protect/controller credentials are placeholders
    /// and secrets are masked. Null for non-managed profiles, missing or
    /// unreadable sources, and conversion failures.
    /// </summary>
    string? BuildPreviewMihomoConfig(ProfileItem node, string? userRulesText = null, string? globalRulesText = null);

    /// <summary>
    /// Snapshot of the Mihomo configuration currently loaded by the running
    /// managed pair (including the last successful hot-reload). Null when no
    /// managed pair is running. Secrets are masked.
    /// </summary>
    LoadedCoreConfig? GetLoadedMihomoConfig();

    /// <summary>
    /// Snapshot of the adapted Xray configuration currently loaded by the
    /// running managed pair. Null when no managed pair is running. Secrets are masked.
    /// </summary>
    LoadedCoreConfig? GetLoadedXrayConfig();

    /// <summary>
    /// Returns the parsed routing rules coming from the active managed profile
    /// (from the running plan when active, or converted read-only from the
    /// profile source file before start). Null when unavailable.
    /// </summary>
    ActiveProfileRulesSnapshot? GetActiveProfileRules(ProfileItem? fallbackProfile = null) => null;

    Task<RetResult> ExportDiagnosticLogAsync();
}

/// <summary>
/// UI interaction hooks delegated from ServiceLib back to the active desktop shell.
/// </summary>
public interface IV2FluxUiHost
{
    /// <summary>
    /// Asks the user which subscription format to use. Returns null when the
    /// user cancels or when no UI is available.
    /// </summary>
    Task<SubscriptionMode?> AskSubscriptionModeAsync(IReadOnlyList<string> urls);

    /// <summary>
    /// Shows a blocking error dialog to the user (critical start/rollback failures).
    /// </summary>
    Task ShowErrorAsync(string message);
}
