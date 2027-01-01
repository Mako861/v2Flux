using System.Diagnostics;
using System.Text;

namespace V2Flux.KillSwitch;

/// <summary>Options for arming the OS-level egress guard.</summary>
public sealed record EgressGuardOptions(
    string TunDeviceName,
    string MihomoPath,
    bool AllowLan,
    bool AllowDhcp,
    string? XrayPath = null,
    bool IsKillSwitchBlock = true);

public sealed record EgressGuardResult(bool Ok, string Message)
{
    public static EgressGuardResult Success(string message = "ok") => new(true, message);
    public static EgressGuardResult Failure(string message) => new(false, message);
}

/// <summary>
/// OS-level egress guard (hard kill switch). While armed, traffic is only
/// allowed to loopback, the TUN interface and (optionally) LAN; everything else
/// is dropped. Implementations must be idempotent and safe to call twice.
/// </summary>
public interface IEgressGuard
{
    bool IsArmed { get; }
    string PlatformName { get; }
    Task<EgressGuardResult> ArmAsync(EgressGuardOptions options);
    Task<EgressGuardResult> PromoteToKillSwitchBlockAsync(EgressGuardOptions options)
        => Task.FromResult(EgressGuardResult.Success("promoted"));
    Task<EgressGuardResult> DisarmAsync();
    /// <summary>Removes rules left behind by a previous crashed run.</summary>
    Task<EgressGuardResult> RecoverStaleAsync();
}

public static class EgressGuardFactory
{
    public static IEgressGuard Create()
        => OperatingSystem.IsWindows() ? new WindowsWfpGuard()
            : OperatingSystem.IsLinux() ? new LinuxNftablesGuard()
            : OperatingSystem.IsMacOS() ? new MacOsPfGuard()
            : new UnsupportedGuard();
}

/// <summary>Runs an external firewall utility with explicit ArgumentList and optional stdin.</summary>
internal static class FirewallCommand
{
    public const string TrustedSudoPath = "/usr/bin/sudo";
    public const string TrustedPfctlPath = "/sbin/pfctl";

    private static readonly string[] TrustedNftPaths = ["/usr/sbin/nft", "/sbin/nft", "/usr/bin/nft"];

    public static string ResolveTrustedNftPath()
        => ResolveTrustedPath(TrustedNftPaths, "/usr/sbin/nft");

    public static string ResolveTrustedPath(IReadOnlyList<string> candidates, string fallback)
    {
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate) && IsNotGroupOrOtherWritable(candidate))
            {
                return candidate;
            }
        }
        return fallback;
    }

    public static bool IsNotGroupOrOtherWritable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }
        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) == 0;
        }
        catch
        {
            return false;
        }
    }

    public static Task<EgressGuardResult> RunAsync(string fileName, string arguments, string? stdin = null,
        TimeSpan? timeout = null, int maxOutputChars = 200, bool includeStderrOnSuccess = false)
        => RunCoreAsync(fileName, arguments, argumentList: null, stdin, timeout, maxOutputChars, includeStderrOnSuccess);

    public static Task<EgressGuardResult> RunAsync(string fileName, IReadOnlyList<string> argumentList, string? stdin = null,
        TimeSpan? timeout = null, int maxOutputChars = 200, bool includeStderrOnSuccess = false)
        => RunCoreAsync(fileName, arguments: null, argumentList, stdin, timeout, maxOutputChars, includeStderrOnSuccess);

    private static async Task<EgressGuardResult> RunCoreAsync(string fileName, string? arguments,
        IReadOnlyList<string>? argumentList, string? stdin,
        TimeSpan? timeout, int maxOutputChars, bool includeStderrOnSuccess)
    {
        try
        {
            if (Path.IsPathRooted(fileName) && File.Exists(fileName) && !IsNotGroupOrOtherWritable(fileName))
            {
                return EgressGuardResult.Failure($"{fileName}: untrusted writable permissions");
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardInput = stdin is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (argumentList is not null)
            {
                foreach (var arg in argumentList)
                {
                    startInfo.ArgumentList.Add(arg);
                }
            }
            else if (arguments is not null)
            {
                startInfo.Arguments = arguments;
            }

            using var process = new Process { StartInfo = startInfo };
            process.StartInfo.Environment["LC_ALL"] = "C";
            process.StartInfo.Environment["LANG"] = "C";
            process.Start();
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeoutCts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception cleanup) { ServiceLib.Common.Logging.SaveLog($"v2Flux EgressGuard cleanup failed: {cleanup.GetType().Name}"); }
                return EgressGuardResult.Failure($"{fileName}: timeout");
            }
            var output = (await outputTask).Trim();
            var error = (await errorTask).Trim();
            if (process.ExitCode != 0)
            {
                return EgressGuardResult.Failure($"{fileName}: exit {process.ExitCode} {Truncate(error, maxOutputChars)}");
            }
            if (includeStderrOnSuccess && error.Length > 0)
            {
                output = error + Environment.NewLine + output;
            }
            return EgressGuardResult.Success(string.IsNullOrEmpty(output) ? "ok" : Truncate(output, maxOutputChars));
        }
        catch (Exception ex)
        {
            return EgressGuardResult.Failure($"{fileName}: {ex.GetType().Name}");
        }
    }

    internal static string FormatArgForShim(string arg) => arg.Length == 0 ? "\"\"" : arg;

    internal static bool IsSudoAuthFailure(string message)
        => message.Contains("password is required", StringComparison.OrdinalIgnoreCase)
            || message.Contains("a terminal is required", StringComparison.OrdinalIgnoreCase)
            || message.Contains("authentication", StringComparison.OrdinalIgnoreCase)
            || message.Contains("no tty present", StringComparison.OrdinalIgnoreCase)
            || message.Contains("sorry, try again", StringComparison.OrdinalIgnoreCase);

    internal static EgressGuardResult RedactPassword(EgressGuardResult result, string? password)
    {
        if (string.IsNullOrEmpty(password) || !result.Message.Contains(password, StringComparison.Ordinal))
        {
            return result;
        }
        return result with { Message = result.Message.Replace(password, "[REDACTED]", StringComparison.Ordinal) };
    }

    private static string Truncate(string text, int max)
        => max <= 0 || text.Length <= max ? text : text[..max];
}

/// <summary>No-op guard for unsupported platforms.</summary>
public sealed class UnsupportedGuard : IEgressGuard
{
    public bool IsArmed => false;
    public string PlatformName => "unsupported";
    public Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
        => Task.FromResult(EgressGuardResult.Failure("hard kill switch is not supported on this OS"));
    public Task<EgressGuardResult> DisarmAsync() => Task.FromResult(EgressGuardResult.Success());
    public Task<EgressGuardResult> RecoverStaleAsync() => Task.FromResult(EgressGuardResult.Success());
}

/// <summary>Testable rule text builders for the supported platforms.</summary>
public static class KillSwitchRuleBuilder
{
    public const string NftTable = "v2flux";
    /// <summary>
    /// Anchor under Apple's own anchor point. The stock macOS /etc/pf.conf
    /// evaluates <c>anchor "com.apple/*"</c>, so a root-level anchor such as
    /// plain "v2flux" would be loaded but never evaluated.
    /// </summary>
    public const string PfAnchor = "com.apple/000.v2flux";

    public static string BuildNftablesScript(EgressGuardOptions options)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"table inet {NftTable} {{");
        builder.AppendLine("  chain output {");
        builder.AppendLine("    type filter hook output priority 0; policy drop;");
        builder.AppendLine("    oifname \"lo\" accept");
        builder.AppendLine($"    oifname \"{SanitizeIfName(options.TunDeviceName)}\" accept");
        // Keep Docker / Podman / libvirt bridge traffic and container DNS working across all v2Flux states.
        builder.AppendLine("    oifname { \"docker*\", \"br-*\", \"podman*\", \"cni-podman*\", \"virbr*\" } accept");
        // A root socket alone is insufficient. Require the managed core mark too.
        builder.AppendLine($"    meta skuid 0 meta mark {Core.LinuxEgress.SocketMark} accept");
        if (options.AllowLan)
        {
            // Block DNS/DoT to LAN routers before allowing general LAN traffic so DNS cannot leak past VPN.
            builder.AppendLine("    ip daddr { 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16 } meta l4proto { tcp, udp } th dport { 53, 853 } drop");
            builder.AppendLine("    ip6 daddr { fc00::/7, fe80::/10 } meta l4proto { tcp, udp } th dport { 53, 853 } drop");
            builder.AppendLine("    ip daddr { 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16 } accept");
            builder.AppendLine("    ip6 daddr { fc00::/7, fe80::/10 } accept");
            builder.AppendLine("    ip daddr 224.0.0.0/4 accept");
            builder.AppendLine("    ip6 daddr ff02::/16 accept");
        }
        if (options.AllowDhcp)
        {
            builder.AppendLine("    ip daddr 255.255.255.255 udp dport { 67, 68 } accept");
            builder.AppendLine("    ip6 daddr ff02::1:2 udp dport { 546, 547 } accept");
        }
        builder.AppendLine("  }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    public static string BuildPfRules(EgressGuardOptions options)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# v2Flux hard kill switch");
        // Permit rules come first and the catch-all block is quick, so the
        // anchor result is final and cannot be overridden by later main rules
        // (pf uses last-match semantics).
        builder.AppendLine("pass out quick on lo0 all");
        // macOS pf has no per-binary or fwmark filter, so root covers the tunnel core.
        builder.AppendLine("pass out quick user root all");
        // Allow only the active utun<N> device created for this session; never open utun0..15 broadly.
        var tunName = SanitizeIfName(options.TunDeviceName);
        if (ServiceLib.Common.TunInterfaceProbe.IsUtunName(tunName))
        {
            builder.AppendLine($"pass out quick on {tunName} all");
        }
        if (options.AllowLan)
        {
            // Block DNS/DoT to LAN routers before allowing general LAN traffic.
            builder.AppendLine("block drop out quick proto { tcp, udp } to { 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16, 169.254.0.0/16 } port { 53, 853 }");
            builder.AppendLine("block drop out quick proto { tcp, udp } to { fc00::/7, fe80::/10 } port { 53, 853 }");
            builder.AppendLine("pass out quick to 10.0.0.0/8 all");
            builder.AppendLine("pass out quick to 172.16.0.0/12 all");
            builder.AppendLine("pass out quick to 192.168.0.0/16 all");
            builder.AppendLine("pass out quick to 169.254.0.0/16 all");
            builder.AppendLine("pass out quick to fc00::/7 all");
            builder.AppendLine("pass out quick to fe80::/10 all");
            builder.AppendLine("pass out quick to 224.0.0.0/4 all");
            builder.AppendLine("pass out quick to ff02::/16 all");
        }
        if (options.AllowDhcp)
        {
            builder.AppendLine("pass out quick proto udp from any port 68 to 255.255.255.255 port 67");
            builder.AppendLine("pass out quick proto udp from any port 546 to ff02::1:2 port 547");
        }
        builder.AppendLine("block drop out quick all");
        return builder.ToString();
    }

    /// <summary>
    /// True when the main pf ruleset actually evaluates the anchor. A loaded
    /// anchor that is not referenced by the main ruleset is inert, so the guard
    /// must not report itself armed in that case.
    /// </summary>
    public static bool IsPfAnchorReachable(string anchorName, string? mainRules)
    {
        if (string.IsNullOrWhiteSpace(anchorName) || string.IsNullOrWhiteSpace(mainRules))
        {
            return false;
        }
        foreach (var raw in mainRules.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            // Only a broad outbound quick pass (e.g. `pass out quick all` or `pass quick all`)
            // bypasses the anchor. Scoped rules like `pass quick on lo0 all` or `pass in quick ...`
            // leave general outbound traffic to be evaluated by the anchor.
            if (IsBroadOutboundQuickPass(line))
            {
                return false;
            }
            if (!line.StartsWith("anchor ", StringComparison.Ordinal))
            {
                continue;
            }
            var firstQuote = line.IndexOf('"');
            var lastQuote = line.LastIndexOf('"');
            if (firstQuote < 0 || lastQuote <= firstQuote)
            {
                continue;
            }
            var pattern = line[(firstQuote + 1)..lastQuote];
            if (MatchesPfAnchorPattern(pattern, anchorName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsBroadOutboundQuickPass(string line)
    {
        if (!line.StartsWith("pass ", StringComparison.Ordinal))
        {
            return false;
        }
        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var hasQuick = false;
        for (var i = 1; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Equals("quick", StringComparison.Ordinal))
            {
                hasQuick = true;
            }
            else if (token is "in" or "on" or "to" or "from" or "proto" or "port" or "user")
            {
                return false;
            }
        }
        return hasQuick;
    }

    private static bool MatchesPfAnchorPattern(string pattern, string anchorName)
    {
        var name = anchorName.Trim('/');
        var rule = pattern.Trim('/');
        if (rule.Length == 0)
        {
            return false;
        }
        if (!rule.Contains('*'))
        {
            return string.Equals(rule, name, StringComparison.Ordinal);
        }
        var prefix = rule[..rule.IndexOf('*')];
        return name.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static string SanitizeIfName(string name)
    {
        var safe = new string((name ?? string.Empty).Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.').ToArray());
        return safe.Length == 0 ? "v2flux_tun" : safe;
    }
}
