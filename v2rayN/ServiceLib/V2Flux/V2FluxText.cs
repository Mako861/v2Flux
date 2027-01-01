#nullable enable
using System.Globalization;
using System.Resources;

namespace ServiceLib.V2Flux;

/// <summary>
/// Mod-owned localization accessor backed by V2FluxStrings.resx / V2FluxStrings.ru.resx,
/// keeping upstream ResUI.resx untouched during v2RayN syncs.
/// </summary>
public static class V2FluxText
{
    private static readonly ResourceManager Resources =
        new("ServiceLib.V2Flux.Resx.V2FluxStrings", typeof(V2FluxText).Assembly);

    public static string Get(string key, CultureInfo? culture = null)
        => Resources.GetString(key, culture ?? CultureInfo.CurrentUICulture) ?? key;

    public static string HotReloadNotRunning => Get(nameof(HotReloadNotRunning));
    public static string HotReloadNoController => Get(nameof(HotReloadNoController));
    public static string HotReloadTunChanged => Get(nameof(HotReloadTunChanged));
    public static string HotReloadBuildFailed => Get(nameof(HotReloadBuildFailed));
    public static string HotReloadPlanChanged => Get(nameof(HotReloadPlanChanged));
    public static string HotReloadRulesNotConfirmed => Get(nameof(HotReloadRulesNotConfirmed));

    public static string DiagSafetyFailed => Get(nameof(DiagSafetyFailed));
    public static string DiagCreated => Get(nameof(DiagCreated));
    public static string DiagFailed => Get(nameof(DiagFailed));
    public static string DiagSanitizedHeader => Get(nameof(DiagSanitizedHeader));

    public static string KillSwitchArmed => Get(nameof(KillSwitchArmed));
    public static string KillSwitchCleanupPending => Get(nameof(KillSwitchCleanupPending));
    public static string KillSwitchOff => Get(nameof(KillSwitchOff));
    public static string KillSwitchOn => Get(nameof(KillSwitchOn));

    public static string TunBusyEnabling => Get(nameof(TunBusyEnabling));
    public static string TunBusyDisabling => Get(nameof(TunBusyDisabling));
    public static string TunDisableConfirm => Get(nameof(TunDisableConfirm));
    public static string TunDisableFailed => Get(nameof(TunDisableFailed));
    public static string TunDisabled => Get(nameof(TunDisabled));
    public static string TunEnabled => Get(nameof(TunEnabled));
    public static string TunEnableSaveFailed => Get(nameof(TunEnableSaveFailed));
    public static string TunEnableRestoreFailed => Get(nameof(TunEnableRestoreFailed));
    public static string TunEnablePrivilegesDenied => Get(nameof(TunEnablePrivilegesDenied));
    public static string TunStartupPrivilegesDenied => Get(nameof(TunStartupPrivilegesDenied));

    public static string WfpBypassBlocked => Get(nameof(WfpBypassBlocked));
    public static string WfpBypassBlockedWarmup => Get(nameof(WfpBypassBlockedWarmup));
}
