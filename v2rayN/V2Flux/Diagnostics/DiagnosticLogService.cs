using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;

namespace V2Flux.Diagnostics;

public sealed class DiagnosticSanitizationResult
{
    public required string Text { get; init; }
    public int UrlCount { get; init; }
    public int IpCount { get; init; }
    public int DomainCount { get; init; }
    public int UuidCount { get; init; }
    public int KeyCount { get; init; }
    public int EmailCount { get; init; }
    public int PathCount { get; init; }
    public int RemovedLineCount { get; init; }
}

public static partial class DiagnosticSanitizer
{
    private const string SensitiveKeys = "password|passwd|pass|secret|token|key|apikey|api_key|authorization|auth|publickey|privatekey|shortid|uuid|address|remarks|sni|host|endpoint|user|username";
    private const string Redacted = "<redacted>";
    private static readonly HashSet<string> AssignmentKeys = new(SensitiveKeys.Split('|'), StringComparer.OrdinalIgnoreCase);

    // Free-form share-link names can contain literal spaces after '#'. Drop the rest of that line.
    [GeneratedRegex(@"\b[a-zA-Z][a-zA-Z0-9+.-]*://[^#\s]*(?:#[^\r\n]*)?", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"(?i)\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"(?i)\b[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}\b", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex EmailRegex();

    // Paths can contain spaces. For unstructured input, discard the rest of the line.
    [GeneratedRegex(@"(?<![\w+./\\-])(?:[A-Za-z]:[\\/]|\\\\|/(?!/))[^\r\n]*", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/=_-])(?=[A-Za-z0-9+/_-]*[A-Za-z])[A-Za-z0-9+/_-]{20,}={0,2}(?![A-Za-z0-9+/=_-])", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex KeyRegex();

    [GeneratedRegex(@"(?<![\w.-])eyJ[A-Za-z0-9_-]*\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]*(?![\w.-])", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)(?<![\w.:%-])(?:\[[0-9a-f:.]+(?:%[0-9a-z_.~-]+)?\](?::[0-9]+)?|[0-9a-f:.]+(?:%[0-9a-z_.~-]+)?)(?![\w.:%-])", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex IpCandidateRegex();

    [GeneratedRegex(@"(?i)\b(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{2,59})\b", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex DomainRegex();

    [GeneratedRegex(@"(?i)(?<![\w.-])(?=[a-z0-9.-]*[a-z])[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?:[0-9]+(?![\w:])", RegexOptions.None, matchTimeoutMilliseconds: 150)]
    private static partial Regex HostPortRegex();

    private static readonly Regex SensitiveAssignmentRegex = new(
        @"(?i)(?<![\w-])(?<prefix>[""']?(?:" + SensitiveKeys + @")[""']?[^\S\r\n]*[:=][^\S\r\n]*)(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|[^\r\n]*)",
        RegexOptions.Compiled,
        TimeSpan.FromMilliseconds(150));

    public static DiagnosticSanitizationResult Sanitize(string? input)
    {
        var counters = new Counters();
        var output = new StringBuilder();
        foreach (var rawLine in (input ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = SanitizeLine(rawLine, counters);
            if (ContainsSensitiveData(line))
            {
                counters.RemovedLines++;
                continue;
            }
            output.AppendLine(line);
        }

        return new DiagnosticSanitizationResult
        {
            Text = output.ToString().TrimEnd(),
            UrlCount = counters.Urls,
            IpCount = counters.Ips,
            DomainCount = counters.Domains,
            UuidCount = counters.Uuids,
            KeyCount = counters.Keys,
            EmailCount = counters.Emails,
            PathCount = counters.Paths,
            RemovedLineCount = counters.RemovedLines
        };
    }

    // Defense in depth: scan independently of the replacement regexes. This is not a license to export free-form input.
    public static bool ContainsSensitiveData(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        if (text.Contains("://", StringComparison.Ordinal) || HasSensitiveAssignment(text))
        {
            return true;
        }

        foreach (var part in text.Split([' ', '\t', '\r', '\n', '(', ')', '{', '}', '<', '>', '"', '\'', ',', ';', '=', '|'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var token = part.TrimEnd('.', '!', '?');
            if (token.Length == 0)
            {
                continue;
            }
            if (Guid.TryParseExact(token, "D", out _) || IsEncodedKey(token) || IsCompactToken(token)
                || token.Contains('@') || token.StartsWith('\\') || token.StartsWith('/')
                || (token.Length >= 3 && char.IsAsciiLetter(token[0]) && token[1] == ':' && token[2] is '/' or '\\')
                || LooksLikeIpOrHost(token))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasSensitiveAssignment(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not (':' or '='))
            {
                continue;
            }
            var end = i - 1;
            while (end >= 0 && text[end] is ' ' or '\t')
            {
                end--;
            }
            if (end >= 0 && text[end] is '"' or '\'')
            {
                end--;
            }
            var start = end;
            while (start >= 0 && (char.IsLetterOrDigit(text[start]) || text[start] is '_' or '-'))
            {
                start--;
            }
            if (end == start || !AssignmentKeys.Contains(text[(start + 1)..(end + 1)]))
            {
                continue;
            }
            var value = text.AsSpan(i + 1).TrimStart();
            if (!value.StartsWith(Redacted, StringComparison.Ordinal)
                || (value.Length > Redacted.Length && !char.IsWhiteSpace(value[Redacted.Length]) && value[Redacted.Length] is not (',' or '}' or ']')))
            {
                return true;
            }
        }
        return false;
    }

    private static bool LooksLikeIpOrHost(string token)
    {
        if (token[0] == '[' && token.IndexOf(']') is > 0 and var close
            && IsIpAddress(token[1..close]))
        {
            return true;
        }

        var host = token.Trim('[', ']');
        if (IsIpAddress(host))
        {
            return true;
        }

        var colon = host.LastIndexOf(':');
        if (colon > 0 && colon < host.Length - 1 && host[(colon + 1)..].All(char.IsAsciiDigit))
        {
            var prefix = host[..colon];
            if (IsIpAddress(prefix) || (prefix.Any(char.IsAsciiLetter) && Uri.CheckHostName(prefix) == UriHostNameType.Dns))
            {
                return true;
            }
        }
        return host.Contains('.') && host.Any(char.IsLetter) && Uri.CheckHostName(host) == UriHostNameType.Dns;
    }

    // Keep an exact allowlist: arbitrary tokens ending in "Exception" may be credentials.
    private static bool IsKnownDiagnosticName(string token) => token is
        nameof(InvalidOperationException) or nameof(ArgumentNullException) or nameof(ArgumentOutOfRangeException)
        or nameof(OperationCanceledException) or nameof(ObjectDisposedException) or nameof(UnauthorizedAccessException)
        or nameof(TaskCanceledException) or nameof(DirectoryNotFoundException) or nameof(FileNotFoundException)
        or nameof(System.Net.Http.HttpRequestException) or nameof(NotSupportedException)
        or nameof(NullReferenceException) or "NetworkInterfaceWatcher";

    private static bool IsEncodedKey(string token)
    {
        var value = token.TrimEnd('=');
        return !IsKnownDiagnosticName(token) && value.Length >= 20 && value.Any(char.IsAsciiLetter)
            && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '+' or '/' or '-' or '_');
    }

    private static bool IsCompactToken(string token)
    {
        var parts = token.Split('.');
        return parts.Length is 3 or 5 && parts[0].StartsWith("eyJ", StringComparison.Ordinal)
            && parts.All(part => part.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'));
    }

    private static string SanitizeLine(string line, Counters counters)
    {
        var value = Replace(SensitiveAssignmentRegex, line, "${prefix}" + Redacted, count => counters.Keys += count);
        value = Replace(UrlRegex(), value, "<url>", count => counters.Urls += count);
        value = Replace(PathRegex(), value, "<path>", count => counters.Paths += count);
        value = Replace(EmailRegex(), value, "<email>", count => counters.Emails += count);
        value = Replace(UuidRegex(), value, "<uuid>", count => counters.Uuids += count);
        value = Replace(JwtRegex(), value, "<key>", count => counters.Keys += count);
        value = IpCandidateRegex().Replace(value, match =>
        {
            var token = match.Value.TrimEnd('.'); // Never trim ':'; '::' can be the end of an address.
            if (!IsIpCandidate(token))
            {
                return match.Value;
            }
            counters.Ips++;
            return "<ip>" + match.Value[token.Length..];
        });
        value = Replace(HostPortRegex(), value, "<endpoint>", count => counters.Domains += count);
        value = KeyRegex().Replace(value, match =>
        {
            if (IsKnownDiagnosticName(match.Value)) return match.Value;
            counters.Keys++;
            return "<key>";
        });
        return Replace(DomainRegex(), value, "<domain>", count => counters.Domains += count);
    }

    private static bool IsIpCandidate(string token)
    {
        if (token.Length > 0 && token[0] == '[')
        {
            return IsIpAddress(token[1..token.IndexOf(']')]);
        }
        if (IsIpAddress(token))
        {
            return true;
        }
        var colon = token.IndexOf(':');
        return colon > 0 && colon == token.LastIndexOf(':') && IsIpAddress(token[..colon])
            && colon < token.Length - 1 && token[(colon + 1)..].All(char.IsAsciiDigit);
    }

    private static bool IsIpAddress(string token)
    {
        if (token.Contains(':'))
        {
            var zone = token.IndexOf('%');
            return IPAddress.TryParse(zone < 0 ? token : token[..zone], out var ipv6)
                && ipv6.AddressFamily == AddressFamily.InterNetworkV6;
        }
        // IPAddress.TryParse also accepts a plain integer or shorter numeric forms as IPv4.
        return token.Count(ch => ch == '.') == 3 && IPAddress.TryParse(token, out var ipv4)
            && ipv4.AddressFamily == AddressFamily.InterNetwork;
    }

    private static string Replace(Regex regex, string value, string replacement, Action<int> addCount)
    {
        return regex.Replace(value, match =>
        {
            addCount(1);
            return match.Result(replacement);
        });
    }

    private sealed class Counters
    {
        public int Urls;
        public int Ips;
        public int Domains;
        public int Uuids;
        public int Keys;
        public int Emails;
        public int Paths;
        public int RemovedLines;
    }
}

public static partial class DiagnosticLogService
{
    private static readonly string[] AllowedProtocols =
    [
        "blackhole", "block", "direct", "dns", "dokodemo-door", "freedom", "http", "hysteria2",
        "mixed", "shadowsocks", "socks", "trojan", "tun", "vless", "vmess", "wireguard"
    ];

    [GeneratedRegex(@"\A(?<version>[0-9]{1,6}(?:\.[0-9]{1,6}){1,2})(?:\.(?<revision>[0-9]{1,6}))?(?<suffix>-[0-9]{1,6})?\z")]
    private static partial Regex VersionRegex();

    public static async Task<RetResult> ExportAsync()
    {
        try
        {
            var content = BuildContent();
            if (DiagnosticSanitizer.ContainsSensitiveData(content))
            {
                return new RetResult(false, V2FluxText.DiagSafetyFailed, null);
            }

            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var suffix = Guid.NewGuid().ToString("N")[..8];
            var path = Utils.GetLogPath($"v2flux-diag-{timestamp}-{suffix}.txt");
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(content);
            return new RetResult(true, V2FluxText.DiagCreated, path);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"DiagnosticLogService.ExportAsync: {ex.GetType().Name}");
            return new RetResult(false, V2FluxText.DiagFailed, null);
        }
    }

    private static string BuildContent()
    {
        var config = ConfigTextHandler.Config;
        var tun = config.TunModeItem;
        var v2fl = config.V2FluxItem;
        var omittedVersions = 0;
        var omittedProtocols = 0;
        var timelineSanitized = new DiagnosticSanitizerCounters();
        var sb = new StringBuilder();
        sb.AppendLine("v2Flux diagnostic log");
        sb.AppendLine(V2FluxText.DiagSanitizedHeader);
        sb.AppendLine(CultureInfo.InvariantCulture, $"Created: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"DisplayName: {Global.DisplayName}");
        sb.AppendLine($"TechnicalName: {Global.AppName}");
        sb.AppendLine($"DisplayVersion: {AllowlistedVersion(V2FluxHost.Current.DisplayVersion, ref omittedVersions)}");
        sb.AppendLine($"UpdateVersion: {AllowlistedVersion(V2FluxHost.Current.UpdateVersion, ref omittedVersions)}");
        sb.AppendLine($"OS: {OsFamily()}");
        sb.AppendLine($"OsVersion: {AllowlistedVersion(Environment.OSVersion.Version.ToString(), ref omittedVersions)}");
        sb.AppendLine($"OsArchitecture: {RuntimeInformation.OSArchitecture}");
        sb.AppendLine($"ProcessArchitecture: {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"DotNet: {AllowlistedVersion(Environment.Version.ToString(), ref omittedVersions)}");
        sb.AppendLine($"Administrator: {SafeIsAdministrator()}");
        sb.AppendLine();
        sb.AppendLine("[settings allowlist]");
        sb.AppendLine($"TunEnable: {tun?.EnableTun == true}");
        sb.AppendLine($"TunStack: {AllowlistedTunStack(tun?.Stack)}");
        sb.AppendLine($"TunStrictRoute: {tun?.StrictRoute == true}");
        sb.AppendLine($"TunAutoRoute: {tun?.AutoRoute == true}");
        sb.AppendLine($"TunXrayRouteOnly: {tun?.XrayRouteOnly == true}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TunMtu: {tun?.Mtu ?? 0}");
        sb.AppendLine($"TunDnsMode: {AllowlistedDnsMode(tun?.DnsMode)}");
        sb.AppendLine($"KillSwitchMode: {v2fl?.GetEffectiveKillSwitchMode() ?? ServiceLib.Models.Configs.KillSwitchMode.TunnelOnly}");
        sb.AppendLine($"KillSwitch: {v2fl?.GetEffectiveKillSwitchMode() == ServiceLib.Models.Configs.KillSwitchMode.Strict}");
        sb.AppendLine($"AntiBypass: {v2fl?.GetEffectiveKillSwitchMode() != ServiceLib.Models.Configs.KillSwitchMode.Off}");
        sb.AppendLine($"TunOnly: {v2fl?.TunOnly == true}");
        sb.AppendLine($"DirectXrayEgress: {v2fl?.DirectXrayEgress == true}");
        sb.AppendLine($"DirectDnsForDirectRules: {v2fl?.DirectDnsForDirectRules == true}");
        sb.AppendLine($"DefaultSubscriptionMode: {v2fl?.DefaultSubscriptionMode.ToString() ?? "unknown"}");
        sb.AppendLine($"XrayPresent: {CoreExists("xray")}");
        sb.AppendLine($"MihomoPresent: {CoreExists("mihomo")}");
        sb.AppendLine();
        sb.AppendLine("[core binaries]");
        AppendBinaryInfo(sb, "Xray", "xray");
        AppendBinaryInfo(sb, "Mihomo", "mihomo");
        sb.AppendLine();
        sb.AppendLine("[runtime status]");
        sb.AppendLine($"ManagedCoreRunning: {SafeIsManagedCoreRunning()}");
        sb.AppendLine($"KillSwitchArmed: {SafeIsKillSwitchArmed()}");
        var lastFailure = V2FluxDiagnosticRecorder.GetLastValidationFailure();
        sb.AppendLine($"LastValidationCore: {SanitizeToken(lastFailure.CoreType, "none", timelineSanitized)}");
        sb.AppendLine($"LastValidationExitCode: {(lastFailure.ExitCode.HasValue ? lastFailure.ExitCode.Value.ToString(CultureInfo.InvariantCulture) : "none")}");
        sb.AppendLine();
        sb.AppendLine("[configuration summaries]");
        var liveConfig = Utils.GetBinConfigPath(Global.CoreConfigFileName);
        var configSummaryPath = File.Exists(liveConfig)
            ? liveConfig
            : Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-config.json");
        var livePre = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
        var preSummaryPath = File.Exists(livePre)
            ? livePre
            : Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-configPre.yaml");
        AppendJsonSummary(sb, configSummaryPath, "Config", ref omittedProtocols);
        AppendYamlSummary(sb, preSummaryPath, "ConfigPre");
        if (lastFailure.CoreType is not null && lastFailure.Lines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[last validation output]");
            if (lastFailure.TimestampUtc.HasValue)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"FailedAtUtc: {lastFailure.TimestampUtc.Value:yyyy-MM-dd HH:mm:ss}Z");
            }
            foreach (var rawLine in lastFailure.Lines)
            {
                var clean = DiagnosticSanitizer.Sanitize(rawLine);
                timelineSanitized.Add(clean);
                if (!string.IsNullOrWhiteSpace(clean.Text) && !DiagnosticSanitizer.ContainsSensitiveData(clean.Text))
                {
                    sb.AppendLine($"  {clean.Text}");
                }
            }
        }
        var events = V2FluxDiagnosticRecorder.Snapshot();
        if (events.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[diagnostic timeline]");
            foreach (var ev in events.TakeLast(60))
            {
                var raw = $"{ev.TimestampUtc:HH:mm:ss}Z [{ev.Category}] {ev.Message}";
                var clean = DiagnosticSanitizer.Sanitize(raw);
                timelineSanitized.Add(clean);
                if (!string.IsNullOrWhiteSpace(clean.Text) && !DiagnosticSanitizer.ContainsSensitiveData(clean.Text))
                {
                    sb.AppendLine(clean.Text);
                }
            }
        }
        sb.AppendLine();
        sb.AppendLine("[redaction counters]");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OmittedVersions: {omittedVersions}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OmittedProtocols: {omittedProtocols}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineSanitizedUrls: {timelineSanitized.Urls}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineSanitizedIps: {timelineSanitized.Ips}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineSanitizedDomains: {timelineSanitized.Domains}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineSanitizedPaths: {timelineSanitized.Paths}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineSanitizedKeys: {timelineSanitized.Keys}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"TimelineRemovedLines: {timelineSanitized.RemovedLines}");
        return sb.ToString();
    }

    private static string OsFamily() => OperatingSystem.IsWindows() ? "Windows"
        : OperatingSystem.IsMacOS() ? "macOS"
        : OperatingSystem.IsLinux() ? "Linux"
        : OperatingSystem.IsFreeBSD() ? "FreeBSD" : "Other";

    private static string AllowlistedVersion(string? value, ref int omittedVersions)
    {
        var match = VersionRegex().Match(value ?? string.Empty);
        if (!match.Success)
        {
            omittedVersions++;
            return "unknown";
        }
        var version = match.Groups["version"].Value + match.Groups["suffix"].Value;
        var revision = match.Groups["revision"];
        // Four dotted decimal version components can be indistinguishable from an IPv4 address.
        return revision.Success ? $"{version} (revision {revision.Value})" : version;
    }

    private static void AppendYamlSummary(StringBuilder sb, string path, string name)
    {
        var exists = File.Exists(path);
        sb.AppendLine($"[{name}]");
        sb.AppendLine($"Present: {exists}");
        if (!exists)
        {
            return;
        }
        try
        {
            var info = new FileInfo(path);
            sb.AppendLine(CultureInfo.InvariantCulture, $"Bytes: {info.Length}");
            using var reader = new StreamReader(path);
            var yaml = new YamlDotNet.RepresentationModel.YamlStream();
            yaml.Load(reader);
            var root = yaml.Documents.FirstOrDefault()?.RootNode;
            sb.AppendLine("YamlParsed: True");
            sb.AppendLine(CultureInfo.InvariantCulture, $"TopLevelSections: {(root is YamlDotNet.RepresentationModel.YamlMappingNode map ? map.Children.Count : 0)}");
        }
        catch
        {
            sb.AppendLine("YamlParsed: False");
        }
    }

    private static void AppendJsonSummary(StringBuilder sb, string path, string name, ref int omittedProtocols)
    {
        var exists = File.Exists(path);
        sb.AppendLine($"[{name}]");
        sb.AppendLine($"Present: {exists}");
        if (!exists)
        {
            return;
        }
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject root)
            {
                sb.AppendLine("Parseable: False");
                return;
            }
            var inbounds = root["inbounds"] as JsonArray;
            var outbounds = root["outbounds"] as JsonArray;
            var routing = root["routing"] as JsonObject;
            var dns = root["dns"] as JsonObject;
            sb.AppendLine(CultureInfo.InvariantCulture, $"InboundCount: {inbounds?.Count ?? 0}");
            sb.AppendLine($"InboundProtocols: {ProtocolKinds(inbounds, ref omittedProtocols)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"OutboundCount: {outbounds?.Count ?? 0}");
            sb.AppendLine($"OutboundProtocols: {ProtocolKinds(outbounds, ref omittedProtocols)}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"RoutingRuleCount: {(routing?["rules"] as JsonArray)?.Count ?? 0}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"DnsServerCount: {(dns?["servers"] as JsonArray)?.Count ?? 0}");
        }
        catch
        {
            sb.AppendLine("Parseable: False");
        }
    }

    private static string ProtocolKinds(JsonArray? array, ref int omittedProtocols)
    {
        var protocols = new SortedSet<string>(StringComparer.Ordinal);
        if (array is not null)
        {
            foreach (var item in array)
            {
                if (item is JsonObject entry && entry["protocol"] is JsonValue json && json.TryGetValue<string>(out var value)
                    && Array.Find(AllowedProtocols, allowed => string.Equals(allowed, value, StringComparison.OrdinalIgnoreCase)) is { } canonical)
                {
                    protocols.Add(canonical);
                }
                else
                {
                    omittedProtocols++;
                }
            }
        }
        return protocols.Count == 0 ? "none" : string.Join(',', protocols);
    }

    private static bool CoreExists(string coreName)
    {
        try
        {
            var fileName = OperatingSystem.IsWindows() ? coreName + ".exe" : coreName;
            return File.Exists(Utils.GetBinPath(fileName, coreName));
        }
        catch
        {
            return false;
        }
    }

    private static bool SafeIsAdministrator()
    {
        try { return Utils.IsAdministrator(); }
        catch { return false; }
    }

    private static string AllowlistedTunStack(string? value)
        => value?.ToLowerInvariant() is "system" or "gvisor" or "mixed" ? value.ToLowerInvariant() : "unknown";

    private static void AppendBinaryInfo(StringBuilder sb, string label, string coreName)
    {
        try
        {
            var fileName = OperatingSystem.IsWindows() ? coreName + ".exe" : coreName;
            var path = Utils.GetBinPath(fileName, coreName);
            var exists = File.Exists(path);
            sb.AppendLine($"{label}Present: {exists}");
            if (exists)
            {
                var info = new FileInfo(path);
                sb.AppendLine(CultureInfo.InvariantCulture, $"{label}Bytes: {info.Length}");
            }
        }
        catch
        {
            sb.AppendLine($"{label}Present: False");
        }
    }

    private static string SanitizeToken(string? value, string fallback, DiagnosticSanitizerCounters counters)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }
        var clean = DiagnosticSanitizer.Sanitize(value);
        counters.Add(clean);
        if (string.IsNullOrWhiteSpace(clean.Text) || DiagnosticSanitizer.ContainsSensitiveData(clean.Text))
        {
            return fallback;
        }
        return clean.Text;
    }

    private static bool SafeIsManagedCoreRunning()
    {
        try { return ServiceLib.Manager.CoreManager.Instance.IsManagedCoreRunning; }
        catch { return false; }
    }

    private static bool SafeIsKillSwitchArmed()
    {
        try { return V2FluxHost.Guard.IsHardKillSwitchArmed; }
        catch { return false; }
    }

    private sealed class DiagnosticSanitizerCounters
    {
        public int Urls;
        public int Ips;
        public int Domains;
        public int Paths;
        public int Keys;
        public int RemovedLines;

        public void Add(DiagnosticSanitizationResult result)
        {
            Urls += result.UrlCount;
            Ips += result.IpCount;
            Domains += result.DomainCount;
            Paths += result.PathCount;
            Keys += result.KeyCount;
            RemovedLines += result.RemovedLineCount;
        }
    }

    private static string AllowlistedDnsMode(string? value)
        => value?.ToLowerInvariant() is "fake-ip" or "redir-host" or "hosts" or "disabled" or "native" or "hijack" ? value.ToLowerInvariant() : "default";
}
