using ServiceLib.V2Flux;

namespace ServiceLib.Models.Configs;

public class CoreBasicItem
{
    public bool LogEnabled { get; set; }

    public string Loglevel { get; set; }

    public string DefFingerprint { get; set; }

    public string DefUserAgent { get; set; }

    public string? SendThrough { get; set; }

    public string? BindInterface { get; set; }

    public bool EnableFragment { get; set; }

    public bool EnableFinalFragment { get; set; }

    public bool EnableCacheFile4Sbox { get; set; } = true;
}

public class InItem
{
    public int LocalPort { get; set; }
    public string Protocol { get; set; }
    public bool UdpEnabled { get; set; }
    public bool SniffingEnabled { get; set; } = true;
    public List<string>? DestOverride { get; set; } = ["http", "tls"];
    public bool RouteOnly { get; set; }
    public bool AllowLANConn { get; set; }
    public bool NewPort4LAN { get; set; }
    public string User { get; set; }
    public string Pass { get; set; }
    public bool SecondLocalPortEnabled { get; set; }
}

public class KcpItem
{
    public int Mtu { get; set; }

    public int Tti { get; set; }

    public int UplinkCapacity { get; set; }

    public int DownlinkCapacity { get; set; }

    public int CwndMultiplier { get; set; }

    public int MaxSendingWindow { get; set; }
}

public class GrpcItem
{
    public int? IdleTimeout { get; set; }
    public int? HealthCheckTimeout { get; set; }
    public bool? PermitWithoutStream { get; set; }
    public int? InitialWindowsSize { get; set; }
}

public class GUIItem
{
    public bool AutoRun { get; set; }
    public bool EnableStatistics { get; set; }
    public bool DisplayRealTimeSpeed { get; set; }
    public bool KeepOlderDedupl { get; set; }

    [Obsolete("Use RoutingBasicItem instead.")]
    public int AutoUpdateInterval { get; set; }

    public bool EnableHWA { get; set; } = false;
    public bool EnableLog { get; set; } = true;
    public string? RootCertProvider { get; set; }
    public string? SubConvertUrl { get; set; }
}

public class MsgUIItem
{
    public string? MainMsgFilter { get; set; }
    public bool? AutoRefresh { get; set; }
}

public class UIItem
{
    public bool EnableAutoAdjustMainLvColWidth { get; set; }
    public int MainGirdHeight1 { get; set; }
    public int MainGirdHeight2 { get; set; }
    public EGirdOrientation MainGirdOrientation { get; set; } = EGirdOrientation.Vertical;
    public string? ColorPrimaryName { get; set; }
    public string? CurrentTheme { get; set; }
    public string CurrentLanguage { get; set; }
    public string CurrentFontFamily { get; set; }
    public int CurrentFontSize { get; set; }
    public bool EnableDragDropSort { get; set; }
    public bool DoubleClick2Activate { get; set; } = false;
    public bool AutoHideStartup { get; set; }
    public bool Hide2TrayWhenClose { get; set; }
    public bool MacOSShowInDock { get; set; }
    public List<ColumnItem> MainColumnItem { get; set; }
    public List<WindowSizeItem> WindowSizeItem { get; set; }
    public bool HideColumnIpInfo { get; set; }
    public int? FrozenColumnCount { get; set; }
}

[Obsolete("Use RoutingBasicItem instead.")]
public class ConstItem
{
    public string? SubConvertUrl { get; set; }
    public string? GeoSourceUrl { get; set; }
    public string? SrsSourceUrl { get; set; }
    public string? RouteRulesTemplateSourceUrl { get; set; }
}

public class KeyEventItem
{
    public EGlobalHotkey EGlobalHotkey { get; set; }

    public bool Alt { get; set; }

    public bool Control { get; set; }

    public bool Shift { get; set; }

    public int? KeyCode { get; set; }
}

public class CoreTypeItem
{
    public EConfigType ConfigType { get; set; }

    public ECoreType CoreType { get; set; }
}

public class TunModeItem
{
    public bool EnableTun { get; set; }
    public bool AutoRoute { get; set; } = true;
    public bool StrictRoute { get; set; } = true;
    public bool XrayRouteOnly { get; set; } = true;
    public string Stack { get; set; }
    public int Mtu { get; set; }
    public bool EnableIPv6Address { get; set; }
    public string IcmpRouting { get; set; }
    public bool EnableLegacyProtect { get; set; } = true;
    public bool AutoSystemDnsToGateway { get; set; } = true;
    public string? DnsMode { get; set; }
    public List<string>? RouteExcludeAddress { get; set; }
    public string IPv4Address { get; set; }
    public string IPv6Address { get; set; }
}

public class SpeedTestItem
{
    public int SpeedTestTimeout { get; set; }
    public string SpeedTestUrl { get; set; }
    public string SpeedPingTestUrl { get; set; }
    public int MixedConcurrencyCount { get; set; }
    public string IPAPIUrl { get; set; }
    public string UdpTestTarget { get; set; }
    public int? SpeedTestPageSize { get; set; }
    public int? SpeedTestDelayInterval { get; set; }
}

public class RoutingBasicItem
{
    public string DomainStrategy { get; set; }
    public string DomainStrategy4Singbox { get; set; }
    public string? GeoSourceUrl { get; set; }
    public string? SrsSourceUrl { get; set; }
    public string? RouteRulesTemplateSourceUrl { get; set; }
    public int AutoUpdateInterval { get; set; }
}

public class ColumnItem
{
    public string Name { get; set; }
    public int Width { get; set; }
    public int Index { get; set; }
}

public class Mux4RayItem
{
    public int? Concurrency { get; set; }
    public int? XudpConcurrency { get; set; }
    public string? XudpProxyUDP443 { get; set; }
}

public class Mux4SboxItem
{
    public string Protocol { get; set; }
    public int MaxConnections { get; set; }
    public bool? Padding { get; set; }
}

public class HysteriaItem
{
    public int UpMbps { get; set; }
    public int DownMbps { get; set; }
    public int HopInterval { get; set; } = Global.Hysteria2DefaultHopInt;
}

public class ClashUIItem
{
    public bool EnableIPv6 { get; set; }
    public bool EnableMixinContent { get; set; }
    public int ProxiesSorting { get; set; }
    public bool ProxiesAutoRefresh { get; set; }
    public int ProxiesRefreshInterval { get; set; } = 2;
    public bool ConnectionsAutoRefresh { get; set; }
    public bool ConnectionsStableOrder { get; set; }
    public int ConnectionsRefreshInterval { get; set; } = 2;
    public List<ColumnItem> ConnectionsColumnItem { get; set; }
}

public enum KillSwitchMode
{
    Off = 0,
    TunnelOnly = 1,
    Strict = 2
}

public class V2FluxItem
{
    public string RoutingMode { get; set; } = "rule";
    public string UserRulesText { get; set; } = string.Empty;
    public string GlobalRulesText { get; set; } = V2FluxConstants.DefaultGlobalRulesText;
    public bool GlobalRulesDefaultSeeded { get; set; }
    public bool DoubleClickDefaultApplied { get; set; }
    public bool ThemeDefaultApplied { get; set; }
    public bool TunMtuDefaultApplied { get; set; }
    public KillSwitchMode? KillSwitchMode { get; set; }
    public bool KillSwitchEnabled { get; set; }
    public bool AntiBypassEnabled { get; set; } = true;
    public bool KillSwitchAllowLan { get; set; } = true;
    public bool TunOnly { get; set; } = true;
    public bool DirectDnsForDirectRules { get; set; } = true;
    public bool DirectXrayEgress { get; set; } = true;
    public bool EndpointIndependentNat { get; set; }
    public bool SignatureGuardEnabled { get; set; } = true;
    public bool GlobalIncludeSubscriptionReject { get; set; } = true;
    public DateTime? KillSwitchPausedUntil { get; set; }
    // Legacy migration field from pre-0.1.5 Soft/Hard split (null after normalization).
    public bool? KillSwitchHard { get; set; }
    public bool HardKillSwitchIntroShown { get; set; }
    public bool OnboardingShown { get; set; }
    public bool ConfirmTunDisable { get; set; } = true;
    public bool HideHomeTraffic { get; set; }
    public bool MinimalHomeMode { get; set; }
    public string SubscriptionTrafficDisplayMode { get; set; } = "sub_card";
    public string DefaultSubscriptionMode { get; set; } = "v2flux";
    public Dictionary<string, string>? ExpiryReminderShownBucket { get; set; }
    public Dictionary<string, SubHeaderMetadata>? SubMetadata { get; set; }

    public string GetEffectiveSubscriptionTrafficDisplayMode()
    {
        var mode = SubscriptionTrafficDisplayMode?.Trim().ToLowerInvariant();
        return mode is ("under_button" or "sub_card" or "both" or "hide_if_unlimited")
            ? mode
            : "sub_card";
    }

    public bool NormalizeKillSwitch()
    {
        if (KillSwitchHard.HasValue)
        {
            KillSwitchEnabled = KillSwitchEnabled && KillSwitchHard.Value;
            KillSwitchHard = null;
            if (KillSwitchEnabled)
            {
                KillSwitchMode = Configs.KillSwitchMode.Strict;
            }
            return true;
        }
        return false;
    }

    public KillSwitchMode GetEffectiveKillSwitchMode()
    {
        NormalizeKillSwitch();
        if (KillSwitchMode.HasValue)
        {
            return KillSwitchMode.Value;
        }
        if (KillSwitchEnabled)
        {
            return Configs.KillSwitchMode.Strict;
        }
        return AntiBypassEnabled
            ? Configs.KillSwitchMode.TunnelOnly
            : Configs.KillSwitchMode.Off;
    }

    public void SetKillSwitchMode(KillSwitchMode mode)
    {
        KillSwitchMode = mode;
        KillSwitchHard = null;
        KillSwitchPausedUntil = null;
        KillSwitchEnabled = mode == Configs.KillSwitchMode.Strict;
        AntiBypassEnabled = mode != Configs.KillSwitchMode.Off;
    }
}

public class SystemProxyItem
{
    public ESysProxyType SysProxyType { get; set; }
    public string SystemProxyExceptions { get; set; }
    public bool NotProxyLocalAddress { get; set; } = true;
    public string SystemProxyAdvancedProtocol { get; set; }
    public string? CustomSystemProxyPacPath { get; set; }
    public string? CustomSystemProxyScriptPath { get; set; }
}

public class WebDavItem : ServiceLib.V2Flux.ObservableEntityBase
{
    public string? Url { get => field; set => SetProperty(ref field, value); }
    public string? UserName { get => field; set => SetProperty(ref field, value); }
    public string? Password { get => field; set => SetProperty(ref field, value); }
    public string? DirName { get => field; set => SetProperty(ref field, value); }
}

public class CheckUpdateItem
{
    public bool UpdateViaProxy { get; set; } = true;
    public List<string>? SelectedCoreTypes { get; set; }
    public List<string>? CheckPreReleaseCoreTypes { get; set; }
}

public class Fragment4RayItem
{
    public string? Packets { get; set; }
    public List<string>? Lengths { get; set; }
    public List<string>? Delays { get; set; }
    public string? MaxSplit { get; set; }

    // For migration from old version, remove those properties in the future
    public string? Length { get; set; }

    public string? Interval { get; set; }
    // migration end
}

public class WindowSizeItem
{
    public string TypeName { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

public class SimpleDNSItem
{
    public bool? UseSystemHosts { get; set; }
    public bool? AddCommonHosts { get; set; }
    public bool? FakeIP { get; set; }
    public bool? GlobalFakeIp { get; set; }
    public string? FakeIPRange { get; set; }
    public bool? FakeIPv6 { get; set; }
    public string? FakeIPv6Range { get; set; }
    public bool? BlockBindingQuery { get; set; }
    public bool? BlockAAAAQuery { get; set; }
    public string? DirectDNS { get; set; }
    public string? RemoteDNS { get; set; }
    public string? BootstrapDNS { get; set; }
    public string? Strategy4Freedom { get; set; }
    public string? Strategy4Proxy { get; set; }
    public string? Strategy4ProxyDial { get; set; }
    public bool? ServeStale { get; set; }
    public bool? ParallelQuery { get; set; }
    public string? Hosts { get; set; }
    public string? DirectExpectedIPs { get; set; }
    public bool? EnableHappyEyeballs { get; set; }
}

public class HappyEyeballs4RayItem
{
    public int? TryDelayMs { get; set; }
    public bool? PrioritizeIPv6 { get; set; }
    public int? Interleave { get; set; }
    public int? MaxConcurrentTry { get; set; }
}

public class SubscriptionWorkflowItem
{
    public List<string>? SubIds { get; set; }

    public bool UseProxy { get; set; } = true;

    public bool AutoTestAfterUpdateSubscription { get; set; } = true;

    public bool AutoRemoveInvalidAfterTest { get; set; } = true;

    public bool AutoSortAfterTest { get; set; } = true;
}
