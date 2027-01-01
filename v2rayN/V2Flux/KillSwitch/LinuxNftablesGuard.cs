using System.Text;

namespace V2Flux.KillSwitch;

/// <summary>Linux hard kill switch implemented with a dedicated nftables table.</summary>
public sealed class LinuxNftablesGuard : IEgressGuard
{
    private const string Table = KillSwitchRuleBuilder.NftTable;
    private readonly Func<string, IReadOnlyList<string>, string?, int, Task<EgressGuardResult>> _runCommand;
    private readonly Func<string?> _getSudoPassword;
    private readonly bool _isPrivileged;
    private readonly string _sudoPath;
    private readonly string _nftPath;
    private volatile bool _armed;

    public LinuxNftablesGuard()
        : this(
            (string fileName, IReadOnlyList<string> arguments, string? stdin, int maxOutputChars) =>
                FirewallCommand.RunAsync(fileName, arguments, stdin, maxOutputChars: maxOutputChars),
            () => ServiceLib.Manager.AppManager.Instance.LinuxSudoPwd,
            isPrivileged: null)
    {
    }

    internal LinuxNftablesGuard(
        Func<string, string, string?, int, Task<EgressGuardResult>> runCommand,
        Func<string?> getSudoPassword,
        bool? isPrivileged = null)
        : this(
            (fileName, args, stdin, maxOutputChars) =>
                runCommand(fileName, string.Join(' ', args.Select(FirewallCommand.FormatArgForShim)), stdin, maxOutputChars),
            getSudoPassword,
            isPrivileged)
    {
    }

    internal LinuxNftablesGuard(
        Func<string, IReadOnlyList<string>, string?, int, Task<EgressGuardResult>> runCommand,
        Func<string?> getSudoPassword,
        bool? isPrivileged = null)
    {
        _runCommand = runCommand;
        _getSudoPassword = getSudoPassword;
        _isPrivileged = isPrivileged ?? Environment.IsPrivilegedProcess;
        _sudoPath = FirewallCommand.TrustedSudoPath;
        _nftPath = FirewallCommand.ResolveTrustedNftPath();
    }

    public bool IsArmed => _armed;
    public string PlatformName => "linux/nftables";

    public async Task<EgressGuardResult> ArmAsync(EgressGuardOptions options)
    {
        // Apply delete + create as one nft transaction: either the old table
        // stays untouched (no unprotected window, no lost previous rules) or
        // the new ruleset replaces it atomically.
        var existing = await RunNftAsync(["list", "table", "inet", Table], null);
        var script = (existing.Ok ? $"delete table inet {Table}\n" : string.Empty)
            + KillSwitchRuleBuilder.BuildNftablesScript(options);
        var result = await RunNftScriptAsync(script);
        if (!result.Ok)
        {
            // Keep the platform's real state rather than assuming disarmed.
            _armed = (await RunNftAsync(["list", "table", "inet", Table], null)).Ok;
            return result;
        }
        GuardMarker.Write();
        _armed = true;
        return EgressGuardResult.Success("nftables guard armed");
    }

    public async Task<EgressGuardResult> DisarmAsync()
    {
        var result = await RunNftAsync(["delete", "table", "inet", Table], null);
        if (!result.Ok)
        {
            // Deleting an absent table returns ENOENT on older nft versions.
            // Confirm absence separately; permission/command failures are not success.
            if (!result.Message.Contains("No such file or directory", StringComparison.Ordinal))
            {
                return result;
            }
            var query = $"list table inet {Table}";
            var probe = await RunNftAsync(["list", "table", "inet", Table], null);
            if (probe.Ok || !probe.Message.Contains("No such file or directory", StringComparison.Ordinal)
                || !probe.Message.Contains(query, StringComparison.Ordinal)) return result;
            result = EgressGuardResult.Success("nftables guard already disarmed");
        }
        GuardMarker.Delete();
        _armed = false;
        return result;
    }

    public Task<EgressGuardResult> RecoverStaleAsync() => DisarmAsync();

    private async Task<EgressGuardResult> RunNftScriptAsync(string script, int maxOutputChars = 200)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"v2flux-nft-{Guid.NewGuid():N}.nft");
        try
        {
            WriteOwnerOnlyTempScript(tempPath, script);
            return await RunNftAsync(["-f", tempPath], null, maxOutputChars);
        }
        finally
        {
            TryDeleteTempFile(tempPath);
        }
    }

    private async Task<EgressGuardResult> RunNftAsync(IReadOnlyList<string> arguments, string? stdin, int maxOutputChars = 200)
    {
        if (_isPrivileged)
        {
            return await _runCommand(_nftPath, arguments, stdin, maxOutputChars);
        }

        // First try non-interactive sudo (warm credential cache or NOPASSWD) so the
        // password is never written to stdin unless sudo actually asks for it.
        var nonInteractiveArgs = new List<string>(arguments.Count + 2) { "-n", _nftPath };
        nonInteractiveArgs.AddRange(arguments);
        var result = await _runCommand(_sudoPath, nonInteractiveArgs, stdin, maxOutputChars);
        var password = _getSudoPassword();
        if (!result.Ok && !string.IsNullOrEmpty(password) && FirewallCommand.IsSudoAuthFailure(result.Message))
        {
            // Reset sudo cache (-k) so -S is guaranteed to consume the password line
            // rather than forwarding it into nft. Script rules travel via a 0600 file.
            var stdinArgs = new List<string>(arguments.Count + 5) { "-k", "-S", "-p", string.Empty, _nftPath };
            stdinArgs.AddRange(arguments);
            result = await _runCommand(_sudoPath, stdinArgs, password + "\n", maxOutputChars);
        }
        return FirewallCommand.RedactPassword(result, password);
    }

    private static void WriteOwnerOnlyTempScript(string path, string content)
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
        catch
        {
            // Best-effort cleanup of temp nft script.
        }
    }
}
