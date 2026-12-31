using System.Text;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Models.Configs;
using V2Flux.Core;
using V2Flux.Guard;

namespace V2Flux.Integration;

internal static class ManagedConfigInputs
{
    internal const int DefaultBridgePort = 2080;
    internal const int DefaultProtectPort = 2081;
    // Pre-start preview placeholders (bridge/protect reuse Default*Port). They
    // are never bound, probed or stored; they only keep the generated YAML
    // syntactically valid, and the preview header marks them as placeholders.
    internal const int PreviewControllerPort = 9090;

    /// <summary>
    /// On Linux managed Xray runs unprivileged (no sudo / CAP_NET_ADMIN), so SO_MARK and
    /// SO_BINDTODEVICE fail and nftables meta skuid 0 drops direct Xray packets. Route via
    /// the local v2fl-protect listener on root Mihomo unless the caller is privileged.
    /// </summary>
    internal static bool ShouldUseDirectXrayEgress(Config config)
        => ShouldUseDirectXrayEgress(config, OperatingSystem.IsLinux(), Environment.IsPrivilegedProcess);

    internal static bool ShouldUseDirectXrayEgress(Config config, bool isLinux, bool isPrivileged)
        => (config.V2FluxItem?.DirectXrayEgress ?? true) && (!isLinux || isPrivileged);

    /// <summary>
    /// Converts the source routing rules and server domains exactly like the
    /// running plan does, without reading or writing any plan state. Shared by
    /// adaptation and the pre-start preview so both stay semantically identical.
    /// </summary>
    internal static (ConvertedRules Converted, List<string> ServerDomains) ConvertRouting(
        JsonObject source, BridgePlan plan, IReadOnlyDictionary<string, string> outboundProtocols)
    {
        var routing = RoutingInput.Read(source);
        var converted = XrayRuleConverter.Convert(routing.Rules, plan.MainTag,
            MihomoConfigGenerator.ProxyName, outboundProtocols,
            sourceInboundTags: RoutingInput.ReadSourceInboundTags(source),
            domainStrategy: routing.DomainStrategy, routingScriptPresent: routing.ScriptPresent,
            routingBalancersPresent: routing.BalancersPresent, routingShapeError: routing.ShapeError);
        return (converted, CollectServerDomainsOrIps(source));
    }

    /// <summary>
    /// Builds the TUN settings for Mihomo from the v2RayN TUN options. Kept in
    /// one place so preview, start and hot-reload produce identical settings.
    /// </summary>
    internal static TunSettings BuildTunSettings(TunModeItem? item, V2FluxItem? v2flux = null)
    {
        item ??= new TunModeItem();
        var rawDnsMode = item.DnsMode?.Trim().ToLowerInvariant();
        // v2Flux always captures DNS inside TUN. On Windows the port-53 WFP
        // block is installed only for auto-route + strict-route + dns-mode
        // hijack; without all three, the system resolver (usually the router
        // on a LAN route) or hardcoded LAN resolvers can leak outside the
        // tunnel. Route exclusions are ignored for the same reason: an
        // excluded DNS server would bypass the TUN policy route on Linux.
        // Enhanced DNS mode is separate; legacy redir-host is still honoured.
        var enhancedMode = rawDnsMode is "redir-host" or "redir_host" ? "redir-host" : "fake-ip";
        return new TunSettings(
            Stack: string.IsNullOrWhiteSpace(item.Stack) ? "system" : item.Stack,
            StrictRoute: true,
            Mtu: item.Mtu > 0 ? item.Mtu : 1500,
            DnsMode: enhancedMode,
            RouteExcludeAddress: null,
            AutoRoute: true,
            IPv6: item.EnableIPv6Address,
            TunDnsMode: "hijack",
            DirectDnsForDirectRules: v2flux?.DirectDnsForDirectRules ?? true,
            UdpTimeoutSeconds: 60);
    }

    internal static string TunFingerprint(TunSettings tun)
        => string.Join('|',
            tun.Stack, tun.StrictRoute, tun.Mtu, tun.DnsMode, tun.TunDnsMode ?? string.Empty,
            tun.RouteExcludeAddress is null ? string.Empty : string.Join(",", tun.RouteExcludeAddress),
            tun.Device, tun.FakeIpRange, tun.AutoRoute, tun.IPv6, tun.DirectDnsForDirectRules, tun.UdpTimeoutSeconds);

    internal static string ResolveXrayProcessPath()
    {
        var xrayExecutable = Utils.GetExeName("xray");
        var xrayProcessPath = Utils.GetBinPath(xrayExecutable, ECoreType.Xray.ToString());
        return File.Exists(xrayProcessPath) ? xrayProcessPath : xrayExecutable;
    }

    internal static string ResolveSourcePath(string address)
        => File.Exists(address) ? address : Utils.GetConfigPath(address);

    internal static List<string> CollectServerDomainsOrIps(JsonObject source)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (source["outbounds"] is not JsonArray outbounds)
        {
            return [];
        }

        foreach (var outbound in outbounds.OfType<JsonObject>())
        {
            var tag = outbound["tag"] is JsonValue tagVal && tagVal.TryGetValue<string>(out var t) ? t : null;
            var protocol = outbound["protocol"] is JsonValue protoVal && protoVal.TryGetValue<string>(out var p) ? p : null;
            if (string.Equals(tag, "v2fl-protect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "freedom", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "blackhole", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "dns", StringComparison.OrdinalIgnoreCase)
                || string.Equals(protocol, "loopback", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AddString(outbound["settings"]?["address"], result);
            foreach (var key in new[] { "servers", "vnext" })
            {
                if (outbound["settings"]?[key] is JsonArray servers)
                    foreach (var server in servers.OfType<JsonObject>()) AddString(server["address"], result);
            }
            if (outbound["settings"]?["peers"] is JsonArray peers)
            {
                foreach (var peer in peers.OfType<JsonObject>())
                    if (peer["endpoint"] is JsonValue endpoint && endpoint.TryGetValue<string>(out var text) &&
                        Uri.TryCreate("udp://" + text, UriKind.Absolute, out var uri) && uri.Port > 0)
                        result.Add(uri.IdnHost);
            }
        }
        return result.ToList();
    }

    private static void AddString(JsonNode? node, HashSet<string> result)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            result.Add(text.Trim());
        }
    }

    internal static string NewControllerSecret()
        => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    internal static string ComputeSemanticHash(PlanState state, MihomoMode mode, TunSettings tun,
        string xrayProcessPath, IReadOnlyList<UserRule> userRules, IReadOnlyList<UserRule> globalRules,
        bool includeSubscriptionRejectInGlobal = true, GuardSnapshot? guard = null)
    {
        static string RuleSignature(IReadOnlyList<UserRule> rules)
            => string.Join("\u001e", rules.Where(rule => rule.Enabled).Select(rule =>
                $"{rule.Placement}\u001f{rule.Type}\u001f{rule.Value}\u001f{rule.Policy}\u001f{(rule.Flags is null ? string.Empty : string.Join(',', rule.Flags))}"));
        var builder = new StringBuilder();
        builder.Append("mode=").Append(mode).Append('\n');
        builder.Append("source=").Append(state.Plan.SourceHash).Append('\n');
        builder.Append("directIface=").Append(state.Plan.DirectInterface ?? string.Empty).Append('\n');
        builder.Append("tun=").Append(TunFingerprint(tun)).Append('\n');
        builder.Append("xray=").Append(xrayProcessPath).Append('\n');
        builder.Append("servers=").Append(string.Join('\u001e', state.ServerDomainsOrIps)).Append('\n');
        builder.Append("rules=").Append(string.Join('\u001e', state.Converted.Lines)).Append('\n');
        builder.Append("catch=").Append(state.Converted.CatchAllPolicy).Append('\n');
        builder.Append("incomplete=").Append(state.Converted.Report.Incomplete).Append('\n');
        if (mode == MihomoMode.Global)
        {
            builder.Append("global=").Append(RuleSignature(globalRules)).Append('\n');
            builder.Append("globalReject=").Append(includeSubscriptionRejectInGlobal).Append('\n');
        }
        else
        {
            builder.Append("user=").Append(RuleSignature(userRules)).Append('\n');
        }
        if (guard is { Rules.Count: > 0 } || guard is { DnsPolicies.Count: > 0 })
        {
            builder.Append("guard=").Append(guard.Version).Append('\u001e')
                .Append(string.Join('\u001e', guard.Rules.Select(r => $"{r.Kind}\u001f{r.Pattern}\u001f{r.Action}\u001f{r.NoResolve}"))).Append('\u001e')
                .Append(string.Join('\u001e', guard.DnsPolicies.Select(d => $"{d.Match}\u001f{d.Target}"))).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

}
