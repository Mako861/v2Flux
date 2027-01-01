using System.Text;
using System.Text.RegularExpressions;

namespace V2Flux.KillSwitch;

/// <summary>
/// macOS hard kill switch implemented with a dedicated pf anchor.
/// Uses sudo -n with fallback to sudo -k -S (LinuxSudoPwd), reference-counted
/// pfctl -E / -X tokens, owner-only temp rule files, and PF state flushing.
/// </summary>
public sealed class MacOsPfGuard : IEgressGuard
{
    private const string Anchor = KillSwitchRuleBuilder.PfAnchor;
    private static readonly Regex PfTokenRegex = new(@"Token\s*:\s*(\S+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly Func<string, IReadOnlyList<string>, string?, int, Task<EgressGuardResult>> _runCommand;
    private readonly Func<string?> _getSudoPassword;
    private readonly bool _isPrivileged;
    private readonly Action<string?> _writeMarker;
    private readonly Func<string?> _readMarkerPfToken;
    private readonly Action _deleteMarker;
    private readonly string _sudoPath;
    private readonly string _pfctlPath;
    private string? _pfEnableToken;
    private volatile bool _armed;

    public MacOsPfGuard()
        : this(
            (string fileName, IReadOnlyList<string> arguments, string? stdin, int maxOutputChars) =>
                FirewallCommand.RunAsync(fileName, arguments, stdin, maxOutputChars: maxOutputChars,
                    includeStderrOnSuccess: arguments.Count > 0 && arguments[^1] == "-E"),
            () => ServiceLib.Manager.AppManager.Instance.LinuxSudoPwd,
            isPrivileged: null,
            writeMarker: GuardMarker.Write,
            readMarkerPfToken: GuardMarker.ReadPfToken,
            deleteMarker: GuardMarker.Delete)
    {
    }

    internal MacOsPfGuard(
        Func<string, string, string?, int, Task<EgressGuardResult>> runCommand,
        Func<string?> getSudoPassword,
        bool? isPrivileged = null,
        Action<string?>? writeMarker = null,
        Func<string?>? readMarkerPfToken = null,
        Action? deleteMarker = null)
        : this(
            (fileName, args, stdin, maxOutputChars) =>
                runCommand(fileName, string.Join(' ', args.Select(FirewallCommand.FormatArgForShim)), stdin, maxOutputChars),
            getSudoPassword,
            isPrivileged,
            writeMarker,
            readMarkerPfToken,
            deleteMarker)
    {
    }

    internal MacOsPfGuard(
        Func<string, IReadOnlyList<string>, string?, int, Task<EgressGuardResult>> runCommand,
        Func<string?> getSudoPassword,
        bool? isPrivileged = null,
        Action<string?>? writeMarker = null,
        Func<string?>? readMarkerPfToken = null,
        Action? deleteMarker = null)
    {
        _runCommand = runCommand;
        _getSudoPassword = getSudoPassword;
        _isPrivileged = isPrivileged ?? Environment.IsPrivilegedProcess;
        _writeMarker = writeMarker ?? GuardMarker.Write;
        _readMarkerPfToken = readMarkerPfToken ?? GuardMarker.ReadPfToken;
        _deleteMarker = deleteMarker ?? GuardMarker.Delete;
        _sudoPath = FirewallCommand.TrustedSudoPath;
        _pfctlPath = FirewallCommand.TrustedPfctlPath;
    }

    public bool IsArmed => _armed;
    public string PlatformName => "macos/pf";

    public async Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
    {
        var status = await RunPfAsync(["-s", "info"]);
        if (!status.Ok)
        {
            return EgressGuardResult.Failure("pfctl is unavailable: " + status.Message);
        }

        string? acquiredToken = null;
        if (status.Message.Contains("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            var enable = await RunPfAsync(["-E"], maxOutputChars: 500);
            if (!enable.Ok)
            {
                return EgressGuardResult.Failure("failed to enable pf: " + enable.Message);
            }
            acquiredToken = ParsePfToken(enable.Message);
        }

        var rules = KillSwitchRuleBuilder.BuildPfRules(options);
        var path = Path.Combine(Path.GetTempPath(), $"v2flux-pf-{Guid.NewGuid():N}.conf");
        EgressGuardResult result;
        try
        {
            WriteOwnerOnlyTempFile(path, rules);
            result = await RunPfAsync(["-a", Anchor, "-f", path]);
        }
        finally
        {
            TryDeleteTempFile(path);
        }
        if (!result.Ok)
        {
            await ReleaseTokenIfAnyAsync(acquiredToken);
            return result;
        }

        // A loaded anchor that the main ruleset never evaluates is inert.
        // Verify both that our rules are present and that the stock main
        // ruleset reaches the anchor; otherwise report failure, not "armed".
        var loaded = await RunPfAsync(["-a", Anchor, "-s", "rules"], int.MaxValue);
        if (!loaded.Ok || !HasBlockDropOutRule(loaded.Message))
        {
            await RunPfAsync(["-a", Anchor, "-F", "rules"]);
            await ReleaseTokenIfAnyAsync(acquiredToken);
            var summary = loaded.Message.Length > 200 ? loaded.Message[..200] : loaded.Message;
            return EgressGuardResult.Failure("pf anchor rules were not applied: " + summary);
        }
        var mainRules = await RunPfAsync(["-s", "rules"], int.MaxValue);
        if (!mainRules.Ok || !KillSwitchRuleBuilder.IsPfAnchorReachable(Anchor, mainRules.Message))
        {
            await RunPfAsync(["-a", Anchor, "-F", "rules"]);
            await ReleaseTokenIfAnyAsync(acquiredToken);
            return EgressGuardResult.Failure(
                $"pf anchor {Anchor} is loaded but the main ruleset does not evaluate it; " +
                "add `anchor \"com.apple/*\"` to /etc/pf.conf or update macOS pf configuration");
        }

        // Flush existing PF states only when enforcing a Kill Switch block so
        // ActiveTunnel (TunnelOnly) mode does not tear down the active Xray/user sockets.
        if (options.IsKillSwitchBlock)
        {
            var flushV4 = await RunPfAsync(["-k", "0.0.0.0/0"]);
            if (!flushV4.Ok)
            {
                ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard IPv4 state flush failed: {flushV4.Message}");
            }
            var flushV6 = await RunPfAsync(["-k", "::/0"]);
            if (!flushV6.Ok)
            {
                ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard IPv6 state flush failed: {flushV6.Message}");
            }
        }

        if (!string.IsNullOrEmpty(acquiredToken))
        {
            _pfEnableToken = acquiredToken;
        }
        _writeMarker(_pfEnableToken);
        _armed = true;
        return EgressGuardResult.Success("pf guard armed");
    }

    public async Task<EgressGuardResult> PromoteToKillSwitchBlockAsync(EgressGuardOptions options)
    {
        var flushV4 = await RunPfAsync(["-k", "0.0.0.0/0"]);
        if (!flushV4.Ok)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard IPv4 state flush failed: {flushV4.Message}");
        }
        var flushV6 = await RunPfAsync(["-k", "::/0"]);
        if (!flushV6.Ok)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard IPv6 state flush failed: {flushV6.Message}");
        }
        return EgressGuardResult.Success("pf guard promoted to Kill Switch");
    }

    public async Task<EgressGuardResult> DisarmAsync()
    {
        var result = await RunPfAsync(["-a", Anchor, "-F", "rules"]);
        if (!result.Ok)
        {
            return result;
        }

        var token = _pfEnableToken ?? _readMarkerPfToken();
        if (!string.IsNullOrWhiteSpace(token))
        {
            await ReleaseTokenIfAnyAsync(token);
            _pfEnableToken = null;
        }

        _deleteMarker();
        _armed = false;
        return result;
    }

    public Task<EgressGuardResult> RecoverStaleAsync() => DisarmAsync();

    internal static bool HasBlockDropOutRule(string output)
        => output.Contains("block drop out quick all", StringComparison.Ordinal);

    internal static string? ParsePfToken(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }
        var match = PfTokenRegex.Match(output);
        if (!match.Success)
        {
            return null;
        }
        var token = match.Groups[1].Value.Trim();
        return GuardMarker.IsValidPfToken(token) ? token : null;
    }

    private async Task ReleaseTokenIfAnyAsync(string? token)
    {
        if (!GuardMarker.IsValidPfToken(token))
        {
            if (!string.IsNullOrWhiteSpace(token))
            {
                ServiceLib.Common.Logging.SaveLog("v2Flux MacOsPfGuard rejected invalid pf token");
            }
            return;
        }
        var release = await RunPfAsync(["-X", token!.Trim()]);
        if (!release.Ok)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard token release failed: {release.Message}");
        }
    }

    private async Task<EgressGuardResult> RunPfAsync(IReadOnlyList<string> arguments, int maxOutputChars = 200)
    {
        if (_isPrivileged)
        {
            return await _runCommand(_pfctlPath, arguments, null, maxOutputChars);
        }

        var nonInteractiveArgs = new List<string>(arguments.Count + 2) { "-n", _pfctlPath };
        nonInteractiveArgs.AddRange(arguments);
        var result = await _runCommand(_sudoPath, nonInteractiveArgs, null, maxOutputChars);
        var password = _getSudoPassword();
        if (!result.Ok && !string.IsNullOrEmpty(password) && FirewallCommand.IsSudoAuthFailure(result.Message))
        {
            var stdinArgs = new List<string>(arguments.Count + 5) { "-k", "-S", "-p", string.Empty, _pfctlPath };
            stdinArgs.AddRange(arguments);
            result = await _runCommand(_sudoPath, stdinArgs, password + "\n", maxOutputChars);
        }
        return FirewallCommand.RedactPassword(result, password);
    }

    private static void WriteOwnerOnlyTempFile(string path, string content)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    private static void TryDeleteTempFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception cleanup)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux MacOsPfGuard cleanup failed: {cleanup.GetType().Name}");
        }
    }
}
