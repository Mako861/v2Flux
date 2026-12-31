#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>
/// Subscription format chosen by the user when adding a subscription.
/// </summary>
public enum SubscriptionMode
{
    V2RayN = 0,
    V2Flux = 1
}

/// <summary>
/// Snapshot of a configuration currently loaded by a running core. Content is
/// already masked for display and must never contain raw secrets.
/// </summary>
public sealed record LoadedCoreConfig(
    string Core,
    string Content,
    string Source,
    DateTimeOffset CapturedAtUtc,
    string? Mode = null,
    IReadOnlyList<string>? Notes = null,
    string? FilePath = null,
    string? ProfileName = null,
    string? PlanHash = null,
    bool HotReloaded = false);

/// <summary>
/// Thin integration contract between v2RayN and the v2Flux implementation.
/// Composes focused sub-contracts (<see cref="IV2FluxGuardHost"/>,
/// <see cref="IV2FluxPlanHost"/>, <see cref="IV2FluxConfigViewHost"/>,
/// <see cref="IV2FluxUiHost"/>) so callers can depend on the narrowest seam.
/// The implementation is registered by the UI at startup; when it is not
/// registered, the no-op host keeps stock v2RayN behavior.
/// </summary>
public interface IV2FluxHost : IV2FluxGuardHost, IV2FluxPlanHost, IV2FluxConfigViewHost, IV2FluxUiHost
{
    bool IsEnabled { get; }

    /// <summary>True when the application works only in TUN mode.</summary>
    bool IsTunOnlyMode { get; }

    /// <summary>True when the process can create a TUN device (admin/root/sudo).</summary>
    bool CanStartTun { get; }

    /// <summary>Version shown in the UI, for example 0.1.4.</summary>
    string DisplayVersion { get; }

    /// <summary>Version used by the updater, for example 0.1.4.</summary>
    string UpdateVersion { get; }
}
