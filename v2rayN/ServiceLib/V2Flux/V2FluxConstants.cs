#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>
/// Constants shared by the upstream seams and the v2Flux implementation.
/// Keep these free of UI/DB dependencies.
/// </summary>
public static class V2FluxConstants
{
    public const string ProductName = "v2Flux";
    public const string RepositoryUrl = "https://github.com/Mako861/v2Flux";
    public const string UpstreamRepositoryUrl = "https://github.com/2dust/v2rayN";
    public const string UpdateRepository = "Mako861/v2Flux";
    public const string GuardManifestUrl = "https://raw.githubusercontent.com/Mako861/v2Flux/master/guard/guard-manifest.json";
    public const string GuardManifestCacheFileName = "v2flux-guard-manifest.json";
    public static string CoreVersion { get; } = ReadMetadata(nameof(CoreVersion));
    public static string CoreRevision { get; } = ReadMetadata(nameof(CoreRevision));

    private static string ReadMetadata(string key) => typeof(V2FluxConstants).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value!;

    public const string UserAgentPrefix = "v2Flux/";
    public const string LegacyUserAgentPrefix = "v2rayN/";

    public const string UserRulesMarker = "USER_CUSTOM_RULES";

    /// <summary>
    /// Rules applied before the Global fallback from the first launch: keep
    /// Russian sites/IPs direct even when Global sends everything else to Xray.
    /// </summary>
    public const string DefaultGlobalRulesText = "GEOSITE,category-ru,DIRECT\nGEOIP,RU,DIRECT";

    /// <summary>
    /// GUI updater is enabled: release ZIPs now contain one top-level folder,
    /// which is the layout AmazTool.Upgrade expects. Keep a Windows install test
    /// on the release checklist (layout is validated in build-release-win.sh).
    /// </summary>
    public const bool DisableGuiUpdate = false;

    /// <summary>
    /// Sentinel stored in SubItem/ProfileItem.PreSocksPort for v2Flux
    /// subscriptions before the runtime bridge port is allocated.
    /// </summary>
    public const int PreSocksSentinel = -1;
    public const string TunDeviceName = "v2flux_tun";
    public const string BridgeInboundTag = "v2fl-bridge";
    public const string ProtectOutboundTag = "v2fl-protect";
    public const string ProtectProxyName = "→ Xray";

    public static string UserAgentV2Flux => $"{UserAgentPrefix}{Utils.GetVersionInfo()}";
    public static string UserAgentV2RayN => $"{LegacyUserAgentPrefix}{CoreVersion}";

    public static bool IsV2FluxUserAgent(string? userAgent)
        => userAgent?.StartsWith(UserAgentPrefix, StringComparison.OrdinalIgnoreCase) == true;
}
