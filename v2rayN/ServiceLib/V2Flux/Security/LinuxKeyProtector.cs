using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Tier 1 (Linux): Chrome-style App-Bound broker communicating over a Unix domain socket.
/// The broker daemon (root/systemd) verifies peer PID/UID via SO_PEERCRED and checks
/// /proc/&lt;pid&gt;/exe before wrapping/unwrapping with its root-only host key.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxAppBoundBrokerClient : IMasterKeyProtector
{
    private static readonly TimeSpan BrokerIoTimeout = TimeSpan.FromSeconds(5);
    private readonly string _socketPath;

    public LinuxAppBoundBrokerClient(string socketPath = SecurityProtocol.LinuxBrokerSocketPath)
    {
        _socketPath = socketPath;
    }

    public KeyProtectionTier Tier => KeyProtectionTier.LinuxAppBoundBroker;

    public bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsLinux() || !File.Exists(_socketPath))
            {
                return false;
            }
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.Connect(new UnixDomainSocketEndPoint(_socketPath));
                return socket.Connected
                    && LinuxAppBoundBrokerServer.TryGetPeerCredentials(socket, out _, out var uid)
                    && uid == 0;
            }
            catch
            {
                return false;
            }
        }
    }

    public byte[] Protect(byte[] plaintextKey) => InvokeBroker("protect", plaintextKey);

    public byte[] Unprotect(byte[] wrappedKey) => InvokeBroker("unprotect", wrappedKey);

    private byte[] InvokeBroker(string op, byte[] payload)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(_socketPath));
        if (!LinuxAppBoundBrokerServer.TryGetPeerCredentials(socket, out _, out var uid) || uid != 0)
        {
            throw new CryptographicException("Linux key broker is not owned by root (uid 0).");
        }
        using var stream = new NetworkStream(socket, ownsSocket: false);
        using var timeoutCts = new CancellationTokenSource(BrokerIoTimeout);
        var request = JsonSerializer.Serialize(new BrokerRequest(op, Convert.ToBase64String(payload)), SecurityJsonContext.Default.BrokerRequest);
        SecurityProtocol.WriteFrameAsync(stream, request, timeoutCts.Token).GetAwaiter().GetResult();
        var responseJson = SecurityProtocol.ReadFrameAsync(stream, timeoutCts.Token).GetAwaiter().GetResult();
        var response = JsonSerializer.Deserialize(responseJson, SecurityJsonContext.Default.BrokerResponse)
            ?? throw new CryptographicException("Empty response from Linux key broker.");
        if (!response.Ok || string.IsNullOrEmpty(response.PayloadBase64))
        {
            throw new CryptographicException($"Linux key broker rejected '{op}': {response.Error ?? "unknown"}");
        }
        return Convert.FromBase64String(response.PayloadBase64);
    }
}

/// <summary>
/// Privileged Unix-socket broker server launched via `v2Flux --key-broker-service`.
/// </summary>
[SupportedOSPlatform("linux")]
internal static class LinuxAppBoundBrokerServer
{
    private const int SolSocket = 1;
    private const int SoPeerCred = 17;
    private const int MaxConcurrentClients = 8;
    private static readonly TimeSpan BrokerIoTimeout = TimeSpan.FromSeconds(5);

    [StructLayout(LayoutKind.Sequential)]
    private struct UCred
    {
        public int Pid;
        public uint Uid;
        public uint Gid;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int getsockopt(int sockfd, int level, int optname, out UCred optval, ref int optlen);

    [DllImport("libc", SetLastError = true)]
    private static extern uint geteuid();

    internal static uint GetEffectiveUid() => geteuid();

    internal static bool SupportsPeerCredentials(Architecture architecture)
        => architecture is Architecture.X64 or Architecture.Arm64;

    internal static bool TryGetPeerCredentials(Socket socket, out int pid, out uint uid)
    {
        pid = 0;
        uid = uint.MaxValue;
        if (!OperatingSystem.IsLinux() || !SupportsPeerCredentials(RuntimeInformation.ProcessArchitecture))
            return false;
        var optLen = Marshal.SizeOf<UCred>();
        var fd = (int)socket.SafeHandle.DangerousGetHandle();
        if (getsockopt(fd, SolSocket, SoPeerCred, out var cred, ref optLen) != 0 || optLen != Marshal.SizeOf<UCred>() || cred.Pid <= 0)
        {
            return false;
        }
        pid = cred.Pid;
        uid = cred.Uid;
        return true;
    }

    internal static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var allowedExePath = NormalizePath(Environment.ProcessPath);
        if (string.IsNullOrEmpty(allowedExePath))
        {
            return 1;
        }

        var brokerKey = LoadOrCreateBrokerKey();
        var socketDir = Path.GetDirectoryName(SecurityProtocol.LinuxBrokerSocketPath);
        if (!string.IsNullOrEmpty(socketDir))
        {
            Directory.CreateDirectory(socketDir);
        }
        if (File.Exists(SecurityProtocol.LinuxBrokerSocketPath))
        {
            File.Delete(SecurityProtocol.LinuxBrokerSocketPath);
        }

        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(SecurityProtocol.LinuxBrokerSocketPath));
        // Allow local authenticated users to connect; authorization is enforced via SO_PEERCRED + /proc/<pid>/exe.
        try
        {
            File.SetUnixFileMode(
                SecurityProtocol.LinuxBrokerSocketPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
                UnixFileMode.OtherRead | UnixFileMode.OtherWrite);
        }
        catch
        {
            // Ignore mode adjustment errors on restricted filesystems.
        }
        listener.Listen(16);

        using var semaphore = new SemaphoreSlim(MaxConcurrentClients, MaxConcurrentClients);
        var activeClients = new List<Task>();
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                Socket client;
                try
                {
                    client = await listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    continue;
                }

                activeClients.RemoveAll(t => t.IsCompleted);
                if (!semaphore.Wait(0))
                {
                    client.Dispose();
                    continue;
                }

                activeClients.Add(HandleClientAsync(client, brokerKey, allowedExePath, semaphore, cancellationToken));
            }
        }
        finally
        {
            try
            {
                await Task.WhenAll(activeClients).ConfigureAwait(false);
            }
            catch
            {
                // Individual client errors are isolated.
            }
        }
        return 0;
    }

    private static async Task HandleClientAsync(
        Socket client,
        byte[] brokerKey,
        string allowedExePath,
        SemaphoreSlim semaphore,
        CancellationToken serverToken)
    {
        try
        {
            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            ioCts.CancelAfter(BrokerIoTimeout);
            await HandleClientCoreAsync(client, brokerKey, allowedExePath, ioCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Keep broker alive on malformed or timed-out client connection.
        }
        finally
        {
            client.Dispose();
            semaphore.Release();
        }
    }

    private static async Task HandleClientCoreAsync(Socket client, byte[] brokerKey, string allowedExePath, CancellationToken cancellationToken)
    {
        using var stream = new NetworkStream(client, ownsSocket: false);
        if (!TryGetPeerCredentials(client, out var peerPid, out var peerUid))
        {
            var err = JsonSerializer.Serialize(new BrokerResponse(false, Error: "peercred-failed"), SecurityJsonContext.Default.BrokerResponse);
            await SecurityProtocol.WriteFrameAsync(stream, err, cancellationToken).ConfigureAwait(false);
            return;
        }

        string? callerExe;
        try
        {
            var procExe = $"/proc/{peerPid}/exe";
            callerExe = File.ResolveLinkTarget(procExe, returnFinalTarget: true)?.FullName;
        }
        catch
        {
            callerExe = null;
        }

        if (callerExe is null || !string.Equals(NormalizePath(callerExe), allowedExePath, StringComparison.Ordinal))
        {
            var denied = JsonSerializer.Serialize(new BrokerResponse(false, Error: "unauthorized-caller"), SecurityJsonContext.Default.BrokerResponse);
            await SecurityProtocol.WriteFrameAsync(stream, denied, cancellationToken).ConfigureAwait(false);
            return;
        }

        var reqJson = await SecurityProtocol.ReadFrameAsync(stream, cancellationToken).ConfigureAwait(false);
        var req = JsonSerializer.Deserialize(reqJson, SecurityJsonContext.Default.BrokerRequest);
        if (req is null || string.IsNullOrEmpty(req.PayloadBase64))
        {
            var invalid = JsonSerializer.Serialize(new BrokerResponse(false, Error: "invalid-request"), SecurityJsonContext.Default.BrokerResponse);
            await SecurityProtocol.WriteFrameAsync(stream, invalid, cancellationToken).ConfigureAwait(false);
            return;
        }

        var payload = Convert.FromBase64String(req.PayloadBase64);
        var aad = Encoding.UTF8.GetBytes($"v2Flux.LinuxBroker.v1|{peerUid}|{NormalizePath(callerExe)}");
        byte[] result = req.Op switch
        {
            "protect" => SecurityProtocol.AesGcmWrap(brokerKey, payload, aad),
            "unprotect" => SecurityProtocol.AesGcmUnwrap(brokerKey, payload, aad),
            _ => throw new CryptographicException("Unsupported broker operation."),
        };

        var ok = JsonSerializer.Serialize(new BrokerResponse(true, Convert.ToBase64String(result)), SecurityJsonContext.Default.BrokerResponse);
        await SecurityProtocol.WriteFrameAsync(stream, ok, cancellationToken).ConfigureAwait(false);
    }

    private static byte[] LoadOrCreateBrokerKey()
    {
        var keyPath = SecurityProtocol.LinuxBrokerKeyPath;
        var dir = Path.GetDirectoryName(keyPath);
        if (!string.IsNullOrEmpty(dir))
        {
            FileAclHelper.EnsureOwnerOnlyDirectory(dir);
        }
        if (File.Exists(keyPath))
        {
            var existing = File.ReadAllBytes(keyPath);
            if (existing.Length == 32)
            {
                return existing;
            }
        }
        var fresh = RandomNumberGenerator.GetBytes(32);
        FileAclHelper.WriteAllBytesOwnerOnly(keyPath, fresh);
        return fresh;
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}

/// <summary>
/// Tier 2 (Linux): Freedesktop Secret Service via `secret-tool`, bound to /etc/machine-id,
/// UID, and executable identity via HKDF-SHA256 + AES-256-GCM.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxSecretServiceProtector : IMasterKeyProtector
{
    private static readonly byte[] AppAad = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.LinuxSecretService.v1");

    public KeyProtectionTier Tier => KeyProtectionTier.LinuxSecretService;

    public bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsLinux())
            {
                return false;
            }
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")))
            {
                return false;
            }
            return FindSecretTool() is not null;
        }
    }

    public byte[] Protect(byte[] plaintextKey)
    {
        var kek = TryReadOrCreateKek(createIfMissing: true)
            ?? throw new CryptographicException("Secret Service (secret-tool) failed to store the v2Flux key.");
        var derived = DeriveBoundKey(kek);
        return SecurityProtocol.AesGcmWrap(derived, plaintextKey, AppAad);
    }

    public byte[] Unprotect(byte[] wrappedKey)
    {
        var kek = TryReadOrCreateKek(createIfMissing: false)
            ?? throw new CryptographicException("Secret Service entry for v2Flux key was not found.");
        var derived = DeriveBoundKey(kek);
        return SecurityProtocol.AesGcmUnwrap(derived, wrappedKey, AppAad);
    }

    private static byte[] DeriveBoundKey(byte[] kek)
    {
        var machineId = LinuxMachineFallbackProtector.ReadMachineId();
        var uid = LinuxAppBoundBrokerServer.GetEffectiveUid();
        var salt = SHA256.HashData(Encoding.UTF8.GetBytes($"v2Flux.SecretSvc|{machineId}|{uid}"));
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, kek, 32, salt, AppAad);
    }

    private static byte[]? TryReadOrCreateKek(bool createIfMissing)
    {
        var tool = FindSecretTool();
        if (tool is null)
        {
            return null;
        }
        var (readExit, readOut) = RunTool(
            tool,
            ["lookup", "application", SecurityProtocol.LinuxSecretApp, "scope", SecurityProtocol.LinuxSecretScope],
            stdin: null,
            timeoutMs: 3000);
        if (readExit == 0)
        {
            var trimmed = readOut.Trim();
            if (trimmed.Length > 0)
            {
                try
                {
                    var existing = Convert.FromBase64String(trimmed);
                    if (existing.Length == 32)
                    {
                        return existing;
                    }
                }
                catch { }
            }
        }
        if (!createIfMissing)
        {
            return null;
        }
        var fresh = RandomNumberGenerator.GetBytes(32);
        var (writeExit, _) = RunTool(
            tool,
            ["store", "--label=v2Flux Storage Key", "application", SecurityProtocol.LinuxSecretApp, "scope", SecurityProtocol.LinuxSecretScope],
            stdin: Convert.ToBase64String(fresh),
            timeoutMs: 3000);
        return writeExit == 0 ? fresh : null;
    }

    private static readonly string[] TrustedSecretToolPaths = ["/usr/bin/secret-tool", "/bin/secret-tool"];

    internal static string? FindSecretTool(IEnumerable<string>? candidatePaths = null)
    {
        foreach (var candidate in candidatePaths ?? TrustedSecretToolPaths)
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    private static (int ExitCode, string StdOut) RunTool(string fileName, string[] args, string? stdin, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                RedirectStandardInput = stdin is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, string.Empty);
            }
            if (stdin is not null)
            {
                proc.StandardInput.Write(stdin);
                proc.StandardInput.Flush();
                proc.StandardInput.Close();
            }
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, string.Empty);
            }
            _ = stderr.GetAwaiter().GetResult();
            return (proc.ExitCode, stdout.GetAwaiter().GetResult());
        }
        catch
        {
            return (-1, string.Empty);
        }
    }
}

/// <summary>
/// Tier 3 (Linux headless / CI / WSL fallback): binds key derivation to /etc/machine-id,
/// UID, executable identity, and an external per-user salt file stored outside guiConfigs/
/// ($XDG_STATE_HOME/v2Flux/machine.salt or ~/.local/state/v2Flux/machine.salt, mode 0600).
/// Copying guiConfigs/ alone to another machine is insufficient to decrypt the database.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class LinuxMachineFallbackProtector : IMasterKeyProtector
{
    private static readonly byte[] AppAad = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.LinuxMachine.v1");

    public KeyProtectionTier Tier => KeyProtectionTier.LinuxMachineFallback;
    public bool IsAvailable => OperatingSystem.IsLinux();

    public byte[] Protect(byte[] plaintextKey)
        => SecurityProtocol.AesGcmWrap(DeriveKey(createSalt: true), plaintextKey, AppAad);

    public byte[] Unprotect(byte[] wrappedKey)
        => SecurityProtocol.AesGcmUnwrap(DeriveKey(createSalt: false), wrappedKey, AppAad);

    private static byte[] DeriveKey(bool createSalt)
    {
        var salt = ExternalMachineSalt.LoadOrCreate(GetSaltPath(), createSalt);
        var machineId = ReadMachineId();
        var uid = LinuxAppBoundBrokerServer.GetEffectiveUid();
        var ikm = Encoding.UTF8.GetBytes($"v2Flux.Linux|{machineId}|{uid}");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, AppAad);
    }

    internal static string ReadMachineId()
    {
        foreach (var path in new[] { "/etc/machine-id", "/var/lib/dbus/machine-id" })
        {
            try
            {
                if (File.Exists(path))
                {
                    var id = File.ReadAllText(path).Trim();
                    if (id.Length > 0)
                    {
                        return id;
                    }
                }
            }
            catch { }
        }
        return Environment.MachineName;
    }

    private static string GetSaltPath()
    {
        var stateHome = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        if (string.IsNullOrWhiteSpace(stateHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            stateHome = Path.Combine(home, ".local", "state");
        }
        return Path.Combine(stateHome, "v2Flux", "machine.salt");
    }
}
