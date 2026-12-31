using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;
using V2Flux.Guard;

namespace V2Flux.Core;

internal sealed record MihomoExpectedRule(string Type, string Payload, string Policy, bool IsUserRule = false);

public static class MihomoConfigGenerator
{
    public const string ProxyName = "→ Xray";


    public static string Generate(MihomoGenerationInput input) => Generate(input, out _, out _);

    internal static string Generate(MihomoGenerationInput input, out int ruleCount)
        => Generate(input, out ruleCount, out _);

    internal static string Generate(MihomoGenerationInput input, out int ruleCount,
        out IReadOnlyList<MihomoExpectedRule> expectedRules)
    {
        var tun = input.Tun ?? new TunSettings();
        if (tun.DnsMode is not ("fake-ip" or "redir-host"))
        {
            throw new ArgumentException("Unsupported DNS enhanced mode.");
        }
        if (tun.TunDnsMode is not (null or "disabled" or "native" or "hijack"))
        {
            throw new ArgumentException("Unsupported TUN DNS mode.");
        }
        if (Convert.FromBase64String(input.Plan.ProtectKeyBase64).Length != 16)
        {
            throw new ArgumentException("AES-128 protect key must contain exactly 16 bytes.");
        }
        if (input.ControllerPort is < 1 or > 65535 || input.ControllerPort == input.Plan.BridgePort || input.ControllerPort == input.Plan.ProtectPort)
        {
            throw new ArgumentException("Invalid or conflicting controller port.");
        }
        var builder = new StringBuilder();
        var expected = new List<MihomoExpectedRule>();
        AppendGeneralSettings(builder, input, tun);
        AppendTun(builder, tun);
        AppendBridge(builder, input.Plan);
        AppendDns(builder, tun, input.ServerDomainsOrIps ?? [], input.Guard);
        AppendRouting(builder, input, expected);

        var yaml = builder.ToString();
        ruleCount = ValidateYaml(yaml);
        if (expected.Count != ruleCount)
        {
            throw new InvalidOperationException($"Generated rule count mismatch: YAML has {ruleCount}, expected list has {expected.Count}.");
        }
        expectedRules = expected;
        return yaml;
    }

    private static void AppendGeneralSettings(StringBuilder builder, MihomoGenerationInput input, TunSettings tun)
    {
        var report = input.ConvertedRules.Report;
        builder.AppendLine($"# v2Flux routing conversion: skipped={report.Skipped.Count}, incomplete={Bool(report.Incomplete)}");
        builder.AppendLine("mode: rule");
        if (OperatingSystem.IsLinux())
            builder.AppendLine($"routing-mark: {LinuxEgress.SocketMark}");
        builder.AppendLine($"ipv6: {Bool(tun.IPv6)}");
        builder.AppendLine("log-level: info");
        builder.AppendLine("enable-process: true");
        builder.AppendLine("find-process-mode: strict");
        builder.AppendLine("geodata-mode: true");
        builder.AppendLine("geodata-loader: memconservative");
        builder.AppendLine("unified-delay: true");
        builder.AppendLine($"external-controller: '127.0.0.1:{input.ControllerPort}'");
        if (input.ControllerSecret is { } secret) builder.AppendLine($"secret: {Quote(secret)}");
    }

    private static void AppendTun(StringBuilder builder, TunSettings tun)
    {
        builder.AppendLine("tun:");
        builder.AppendLine("  enable: true");
        builder.AppendLine($"  stack: {Quote(tun.Stack)}");
        builder.AppendLine($"  strict-route: {Bool(tun.StrictRoute)}");
        builder.AppendLine($"  auto-route: {Bool(tun.AutoRoute)}");
        builder.AppendLine("  auto-detect-interface: true");
        if (!OperatingSystem.IsMacOS()) builder.AppendLine($"  device: {Quote(tun.Device)}");
        builder.AppendLine($"  mtu: {tun.Mtu}");
        if (tun.UdpTimeoutSeconds > 0)
        {
            builder.AppendLine($"  udp-timeout: {tun.UdpTimeoutSeconds}");
        }
        if (tun.TunDnsMode is { } tunDnsMode)
        {
            // System DNS handling of sing-tun: disabled / native / hijack.
            // This is separate from dns.enhanced-mode (fake-ip / redir-host).
            builder.AppendLine($"  dns-mode: {Quote(tunDnsMode)}");
        }
        builder.AppendLine("  dns-hijack:");
        builder.AppendLine("    - 'any:53'");
        builder.AppendLine("    - 'tcp://any:53'");
        if (tun.RouteExcludeAddress is { Count: > 0 })
        {
            builder.AppendLine("  route-exclude-address:");
            foreach (var value in tun.RouteExcludeAddress) builder.AppendLine($"    - {Quote(value)}");
        }
    }

    private static void AppendBridge(StringBuilder builder, BridgePlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.DirectInterface))
        {
            builder.AppendLine("listeners:");
            builder.AppendLine("  - name: v2fl-protect");
            builder.AppendLine("    type: socks");
            builder.AppendLine("    listen: 127.0.0.1");
            builder.AppendLine($"    port: {plan.ProtectPort}");
            builder.AppendLine("    users:");
            builder.AppendLine("      - username: 'v2fl'");
            builder.AppendLine($"        password: {Quote(plan.ProtectKeyBase64)}");
            builder.AppendLine("    udp: true");
            builder.AppendLine("    proxy: DIRECT");
        }
        builder.AppendLine("proxies:");
        builder.AppendLine($"  - name: {Quote(ProxyName)}");
        builder.AppendLine("    type: socks5");
        builder.AppendLine("    server: 127.0.0.1");
        builder.AppendLine($"    port: {plan.BridgePort}");
        builder.AppendLine($"    username: {Quote(plan.BridgeUser)}");
        builder.AppendLine($"    password: {Quote(plan.BridgePass)}");
        builder.AppendLine("    udp: true");
        builder.AppendLine("proxy-groups:");
        builder.AppendLine("  - name: GLOBAL");
        builder.AppendLine("    type: select");
        builder.AppendLine("    proxies:");
        builder.AppendLine($"      - {Quote(ProxyName)}");
    }

    private static void AppendDns(StringBuilder builder, TunSettings tun, IEnumerable<string> serverValues, GuardSnapshot? guard = null)
    {
        builder.AppendLine("dns:");
        builder.AppendLine("  enable: true");
        builder.AppendLine("  cache-algorithm: arc");
        builder.AppendLine($"  ipv6: {Bool(tun.IPv6)}");
        builder.AppendLine($"  enhanced-mode: {tun.DnsMode}");
        builder.AppendLine($"  fake-ip-range: {Quote(tun.FakeIpRange)}");
        builder.AppendLine("  respect-rules: true");
        builder.AppendLine($"  direct-nameserver-follow-policy: {Bool(!tun.DirectDnsForDirectRules)}");
        builder.AppendLine("  default-nameserver:");
        builder.AppendLine("    - '1.1.1.1'");
        builder.AppendLine("    - '8.8.8.8'");
        builder.AppendLine("  direct-nameserver:");
        if (tun.DirectDnsForDirectRules)
        {
            builder.AppendLine("    - 'system'");
        }
        builder.AppendLine("    - 'https://1.1.1.1/dns-query'");
        builder.AppendLine("    - 'https://8.8.8.8/dns-query'");
        builder.AppendLine("  nameserver:");
        builder.AppendLine("    - 'https://1.1.1.1/dns-query'");
        builder.AppendLine("    - 'https://8.8.8.8/dns-query'");
        builder.AppendLine("  proxy-server-nameserver:");
        if (tun.DirectDnsForDirectRules)
        {
            builder.AppendLine("    - 'system'");
        }
        builder.AppendLine("    - 'https://1.1.1.1/dns-query'");
        builder.AppendLine("    - 'https://8.8.8.8/dns-query'");
        builder.AppendLine("  fake-ip-filter:");
        builder.AppendLine("    - '+.lan'");
        builder.AppendLine("    - '+.local'");
        builder.AppendLine("    - '+.localdomain'");
        builder.AppendLine("    - 'geosite:private'");
        builder.AppendLine("    - 'localhost.ptlogin2.qq.com'");
        builder.AppendLine("    - '+.home.arpa'");
        builder.AppendLine("    - '+.localhost'");
        builder.AppendLine("    - '+.in-addr.arpa'");
        builder.AppendLine("    - '+.ip6.arpa'");
        // VoIP / WebRTC / STUN
        builder.AppendLine("    - '+.discord.media'");
        builder.AppendLine("    - '+.stun.*.*'");
        builder.AppendLine("    - '+.stun.*.*.*'");
        builder.AppendLine("    - '+.stun.*.*.*.*'");
        builder.AppendLine("    - 'stun.*.*'");
        builder.AppendLine("    - 'stun.*.*.*'");
        // NTP
        builder.AppendLine("    - '+.pool.ntp.org'");
        builder.AppendLine("    - 'time.windows.com'");
        builder.AppendLine("    - 'time.cloudflare.com'");
        builder.AppendLine("    - 'time.google.com'");
        builder.AppendLine("    - 'time.apple.com'");
        builder.AppendLine("    - 'time.nist.gov'");
        // Tunnels / Mesh VPNs
        builder.AppendLine("    - 'engage.cloudflareclient.com'");
        builder.AppendLine("    - '+.argotunnel.com'");
        builder.AppendLine("    - '+.tailscale.com'");
        builder.AppendLine("    - '+.ts.net'");
        // WSL2 / Docker / Hyper-V internal domains
        builder.AppendLine("    - '+.docker.internal'");
        builder.AppendLine("    - '+.mshome.net'");
        builder.AppendLine("    - '+.wsl.localhost'");
        // OS connectivity checks
        builder.AppendLine("    - '+.msftconnecttest.com'");
        builder.AppendLine("    - '+.msftncsi.com'");
        builder.AppendLine("    - 'connectivitycheck.gstatic.com'");
        builder.AppendLine("    - 'captive.apple.com'");
        var serverDomains = serverValues
            .Where(x => !string.IsNullOrWhiteSpace(x) && !IsIp(x.Trim()))
            .Select(x => x.Trim())
            .Where(x => !XrayRuleConverter.HasUnsafeLineCharacters(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var value in serverDomains) builder.AppendLine($"    - {Quote(value)}");
        var hasGuardPolicies = guard is { DnsPolicies.Count: > 0 };
        if (serverDomains.Count > 0 || hasGuardPolicies)
        {
            var directTarget = tun.DirectDnsForDirectRules ? "system" : "https://1.1.1.1/dns-query";
            var seenPolicyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            builder.AppendLine("  nameserver-policy:");
            foreach (var domain in serverDomains)
            {
                if (!seenPolicyKeys.Add(domain))
                {
                    continue;
                }
                // Always resolve VPN server domains directly via DoH (never via v2fl-xray
                // and never leaking to ISP/system DNS) to prevent both circular DNS deadlocks
                // and plaintext DNS leaks.
                builder.AppendLine($"    {Quote(domain)}:");
                builder.AppendLine("      - 'https://1.1.1.1/dns-query#DIRECT'");
                builder.AppendLine("      - 'https://8.8.8.8/dns-query#DIRECT'");
            }
            if (guard is { DnsPolicies.Count: > 0 })
            {
                foreach (var policy in guard.DnsPolicies)
                {
                    if (string.IsNullOrWhiteSpace(policy.Match) || string.IsNullOrWhiteSpace(policy.Target))
                    {
                        continue;
                    }
                    if (!seenPolicyKeys.Add(policy.Match))
                    {
                        continue;
                    }
                    var target = string.Equals(policy.Target, GuardDnsTargets.DirectDnsSentinel, StringComparison.Ordinal)
                        ? directTarget
                        : policy.Target;
                    builder.AppendLine($"    {Quote(policy.Match)}: {Quote(target)}");
                }
            }
        }
    }

    private static void AppendRouting(StringBuilder builder, MihomoGenerationInput input, List<MihomoExpectedRule> expected)
    {
        var report = input.ConvertedRules.Report;
        builder.AppendLine("rules:");
        builder.AppendLine("  #region v2Flux system rules");
        // In direct Xray egress mode, Xray binds to the physical interface via
        // sockopt.interface and bypasses TUN, so no top-level PROCESS-* rule for
        // Xray is needed (note that mandatory guard rules below still use
        // PROCESS-*-REGEX under find-process-mode: strict).
        if (string.IsNullOrWhiteSpace(input.Plan.DirectInterface))
        {
            if (input.XrayProcessPath.Contains(','))
                throw new ArgumentException("Xray process path cannot contain a comma.");
            var isPath = input.XrayProcessPath.Contains('/') || input.XrayProcessPath.Contains('\\');
            var processType = isPath ? "PROCESS-PATH" : "PROCESS-NAME";
            var processRule = $"{processType},{input.XrayProcessPath}";
            builder.AppendLine($"  - {Quote($"{processRule},DIRECT")}");
            expected.Add(new(processType, input.XrayProcessPath, "DIRECT"));
            var processName = System.IO.Path.GetFileName(input.XrayProcessPath);
            if (isPath && !string.IsNullOrWhiteSpace(processName))
            {
                builder.AppendLine($"  - {Quote($"PROCESS-NAME,{processName},DIRECT")}");
                expected.Add(new("PROCESS-NAME", processName, "DIRECT"));
            }
        }
        builder.AppendLine("  - 'GEOSITE,private,DIRECT'");
        expected.Add(new("GEOSITE", "private", "DIRECT"));
        builder.AppendLine("  - 'GEOIP,private,DIRECT,no-resolve'");
        expected.Add(new("GEOIP", "private", "DIRECT"));
        foreach (var serverDomain in (input.ServerDomainsOrIps ?? [])
            .Where(x => !string.IsNullOrWhiteSpace(x) && !IsIp(x.Trim()))
            .Select(x => x.Trim())
            .Where(x => !XrayRuleConverter.HasUnsafeLineCharacters(x) && !x.Contains(','))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            builder.AppendLine($"  - {Quote($"DOMAIN,{serverDomain},DIRECT")}");
            expected.Add(new("DOMAIN", serverDomain, "DIRECT"));
        }
        builder.AppendLine("  #endregion v2Flux system rules");
        AppendMandatoryGuardRules(builder, input.Guard, expected);
        if (input.Mode == MihomoMode.Global)
        {
            var directLines = input.ConvertedRules.Lines
                .Where(line => IsSubscriptionGlobalAllowedRule(line, input.IncludeSubscriptionRejectInGlobal))
                .ToList();
            if (directLines.Count > 0)
            {
                builder.AppendLine("  #region subscription direct rules");
                foreach (var line in directLines) AppendRuleLine(builder, line, expected);
                builder.AppendLine("  #endregion subscription direct rules");
            }
        }
        else
        {
            var activeUserRules = input.UserRules?.Where(x => x.Enabled).ToList() ?? [];
            var upRules = activeUserRules.Where(x => x.Placement == UserRulePlacement.Top).ToList();
            var downRules = activeUserRules.Where(x => x.Placement == UserRulePlacement.Bottom).ToList();
            var hasUpMarker = input.ConvertedRules.Lines.Contains(XrayRuleConverter.UserUpRulesInsertion);
            var hasDownMarker = input.ConvertedRules.Lines.Contains(XrayRuleConverter.UserDownRulesInsertion);
            var hasLegacyMarker = input.ConvertedRules.Lines.Contains(XrayRuleConverter.UserRulesInsertion);

            // Fallback for USER_UP_RULES when absent: below system rules, before subscription rules.
            if (!hasUpMarker && !hasLegacyMarker)
            {
                AppendUserRules(builder, upRules, expected, downRules.Count > 0 ? "v2Flux user up rules" : "v2Flux user rules", skipEmpty: true);
            }

            builder.AppendLine("  #region subscription rules");
            foreach (var line in input.ConvertedRules.Lines)
            {
                if (line == XrayRuleConverter.UserUpRulesInsertion)
                {
                    AppendUserRules(builder, upRules, expected, "v2Flux user up rules");
                }
                else if (line == XrayRuleConverter.UserDownRulesInsertion)
                {
                    AppendUserRules(builder, downRules, expected, "v2Flux user down rules");
                }
                else if (line == XrayRuleConverter.UserRulesInsertion)
                {
                    if (!hasUpMarker)
                    {
                        AppendUserRules(builder, upRules, expected);
                    }
                }
                else
                {
                    AppendRuleLine(builder, line, expected);
                }
            }
            builder.AppendLine("  #endregion subscription rules");

            // Fallback for USER_DOWN_RULES when absent: right before final MATCH.
            if (!hasDownMarker)
            {
                AppendUserRules(builder, downRules, expected, "v2Flux user down rules", skipEmpty: true);
            }
        }
        var fallback = ProxyName;
        if (input.Mode == MihomoMode.Global)
        {
            AppendUserRules(builder, input.GlobalUserRules, expected, "v2Flux global rules", skipEmpty: true);
        }
        else
        {
            if (report.Incomplete) builder.AppendLine("  # warning: incomplete routing conversion; using Xray as the fail-safe fallback.");
            else fallback = input.ConvertedRules.CatchAllPolicy ?? ProxyName;
        }
        builder.AppendLine($"  - {Quote($"MATCH,{fallback}")}");
        expected.Add(new("MATCH", string.Empty, fallback));
    }

    internal static int CountSubscriptionRules(ConvertedRules rules, MihomoMode mode, bool includeReject)
        => rules.Lines.Count(line => mode == MihomoMode.Global
            ? IsSubscriptionGlobalAllowedRule(line, includeReject)
            : !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'));

    private static bool IsSubscriptionGlobalAllowedRule(string line, bool includeReject)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#')
            || trimmed == XrayRuleConverter.UserRulesInsertion
            || trimmed == XrayRuleConverter.UserUpRulesInsertion
            || trimmed == XrayRuleConverter.UserDownRulesInsertion)
        {
            return false;
        }
        var parts = trimmed.Split(',');
        if (parts.Length < 2)
        {
            return false;
        }
        var last = parts[^1].Trim();
        var policy = last.Equals("no-resolve", StringComparison.OrdinalIgnoreCase) && parts.Length >= 3
            ? parts[^2].Trim()
            : last;
        if (policy.Equals("DIRECT", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return includeReject
            && (policy.Equals("REJECT", StringComparison.OrdinalIgnoreCase)
                || policy.Equals("REJECT-DROP", StringComparison.OrdinalIgnoreCase));
    }

    private static void AppendMandatoryGuardRules(StringBuilder builder, GuardSnapshot? guard, List<MihomoExpectedRule> expected)
    {
        if (guard is not { Rules.Count: > 0 })
        {
            return;
        }
        builder.AppendLine("  #region v2Flux mandatory guard rules");
        foreach (var rule in guard.Rules)
        {
            var type = rule.Kind switch
            {
                GuardMatchKind.ProcessPathRegex => "PROCESS-PATH-REGEX",
                GuardMatchKind.ProcessNameRegex => "PROCESS-NAME-REGEX",
                GuardMatchKind.ProcessPathExact => "PROCESS-PATH",
                GuardMatchKind.Geosite => "GEOSITE",
                GuardMatchKind.DomainSuffix => "DOMAIN-SUFFIX",
                GuardMatchKind.DomainFull => "DOMAIN",
                GuardMatchKind.Geoip => "GEOIP",
                GuardMatchKind.IpCidr => rule.Pattern.Contains(':') ? "IP-CIDR6" : "IP-CIDR",
                _ => null
            };
            if (type is null || string.IsNullOrWhiteSpace(rule.Pattern))
            {
                continue;
            }
            if (XrayRuleConverter.HasUnsafeLineCharacters(rule.Pattern)
                || (rule.Kind is not (GuardMatchKind.ProcessPathRegex or GuardMatchKind.ProcessNameRegex)
                    && rule.Pattern.Contains(',')))
            {
                continue;
            }
            var policy = rule.Action == GuardAction.Reject ? "REJECT" : "DIRECT";
            var noResolve = rule.NoResolve && RuleValueUtil.SupportsNoResolve(type) ? ",no-resolve" : string.Empty;
            var line = $"{type},{rule.Pattern},{policy}{noResolve}";
            ValidateRuleLine(line);
            builder.AppendLine($"  - {Quote(line)}");
            expected.Add(new(type, rule.Pattern, policy));
        }
        builder.AppendLine("  #endregion v2Flux mandatory guard rules");
    }

    private static void AppendUserRules(StringBuilder builder, IReadOnlyList<UserRule>? rules,
        List<MihomoExpectedRule> expected, string regionName = "v2Flux user rules", bool skipEmpty = false)
    {
        var active = rules?.Where(x => x.Enabled).ToList() ?? [];
        if (skipEmpty && active.Count == 0)
        {
            return;
        }
        builder.AppendLine($"  # {regionName}: {active.Count} active");
        builder.AppendLine($"  #region {regionName}");
        for (var i = 0; i < active.Count; i++)
        {
            var rule = active[i];
            if (XrayRuleConverter.SafeComment(rule.Comment) is { } comment) builder.AppendLine($"  # {comment}");
            if (rule.Flags is { Count: > 0 })
            {
                if (rule.Flags.Any(flag => !string.Equals(flag, "no-resolve", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("Only the no-resolve flag is supported for user rules.");
                }
                if (!RuleValueUtil.SupportsNoResolve(rule.Type))
                {
                    throw new ArgumentException("The no-resolve flag is supported only for IP-CIDR, IP-CIDR6, GEOIP and IP-ASN user rules.");
                }
            }
            var flags = rule.Flags is { Count: > 0 } ? "," + string.Join(',', rule.Flags) : string.Empty;
            var policy = UserRulesDocument.TryNormalizePolicy(rule.Policy, out var normalized)
                ? normalized == "PROXY" ? ProxyName : normalized
                : rule.Policy;
            var line = $"{rule.Type},{rule.Value},{policy}{flags}";
            ValidateRuleLine(line);
            builder.AppendLine($"  # user-rule-{i + 1}: {rule.Type} -> {policy}");
            builder.AppendLine($"  - {Quote(line)}");
            expected.Add(new(rule.Type, rule.Value, policy, IsUserRule: true));
        }
        builder.AppendLine($"  #endregion {regionName}");
    }

    private static void AppendRuleLine(StringBuilder builder, string line, List<MihomoExpectedRule> expected)
    {
        ValidateRuleLine(line);
        if (line.StartsWith('#'))
        {
            builder.AppendLine($"  {line}");
            return;
        }
        builder.AppendLine($"  - {Quote(line)}");
        expected.Add(ParseExpectedRule(line));
    }

    internal static MihomoExpectedRule ParseExpectedRule(string line)
    {
        var clean = line.EndsWith(",no-resolve", StringComparison.OrdinalIgnoreCase) ? line[..^11] : line;
        var first = clean.IndexOf(',');
        var last = clean.LastIndexOf(',');
        if (first < 0 || last < 0)
        {
            return new(clean.Trim(), string.Empty, string.Empty);
        }
        if (first == last)
        {
            return new(clean[..first].Trim(), string.Empty, clean[(first + 1)..].Trim());
        }
        return new(clean[..first].Trim(), clean[(first + 1)..last], clean[(last + 1)..].Trim());
    }

    private static void ValidateRuleLine(string line)
    {
        if (XrayRuleConverter.HasUnsafeLineCharacters(line))
        {
            throw new ArgumentException("Mihomo rules must not contain line breaks or control characters.");
        }
        if (line.Split(',', 2)[0].Trim().Equals("MATCH", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only the generated final rule may use MATCH.");
        }
    }

    private static bool IsIp(string value)
    {
        var text = value.Split('/', 2)[0];
        return IPAddress.TryParse(text, out _);
    }

    private static string Quote(string value)
    {
        if (XrayRuleConverter.HasUnsafeLineCharacters(value))
        {
            throw new ArgumentException("Mihomo YAML values must not contain line breaks or control characters.");
        }
        return "'" + value.Replace("'", "''") + "'";
    }
    private static string Bool(bool value) => value ? "true" : "false";

    internal static int ValidateYaml(string yaml)
    {
        using var reader = new StringReader(yaml);
        var stream = new YamlStream();
        stream.Load(reader);
        var root = (YamlMappingNode)stream.Documents[0].RootNode;
        return ((YamlSequenceNode)root["rules"]).Children.Count;
    }
}
