using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Windows DPAPI protector with optional Chrome-style App-Bound Elevation Broker.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDpapiProtector : IMasterKeyProtector
{
    private static readonly byte[] Entropy = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.WindowsDpapi.v1");

    public KeyProtectionTier Tier => KeyProtectionTier.WindowsUserDpapi;
    public bool IsAvailable => OperatingSystem.IsWindows();

    public byte[] Protect(byte[] plaintextKey)
        => ProtectedData.Protect(plaintextKey, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] wrappedKey)
        => ProtectedData.Unprotect(wrappedKey, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>
/// Double-wraps the master key: first with user-scoped DPAPI, then via the SYSTEM-level
/// Named Pipe broker which validates the caller executable path and wraps with SYSTEM DPAPI.
/// Matches Chrome App-Bound Encryption (v20) semantics.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsAppBoundBrokerClient : IMasterKeyProtector
{
    private const int SeKernelObject = 6;
    private const uint OwnerSecurityInformation = 0x00000001;
    private static readonly TimeSpan BrokerIoTimeout = TimeSpan.FromSeconds(5);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint GetSecurityInfo(
        SafeHandle handle,
        int objectType,
        uint securityInfo,
        out IntPtr sidOwner,
        out IntPtr sidGroup,
        out IntPtr dacl,
        out IntPtr sacl,
        out IntPtr securityDescriptor);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private readonly WindowsDpapiProtector _userDpapi = new();
    private readonly string _pipeName;

    public WindowsAppBoundBrokerClient(string pipeName = SecurityProtocol.WindowsPipeName)
    {
        _pipeName = pipeName;
    }

    public KeyProtectionTier Tier => KeyProtectionTier.WindowsAppBoundService;

    public bool IsAvailable
    {
        get
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.Connect(150);
                return pipe.IsConnected && IsPipeOwnedByLocalSystem(pipe);
            }
            catch
            {
                return false;
            }
        }
    }

    public byte[] Protect(byte[] plaintextKey)
    {
        var userWrapped = _userDpapi.Protect(plaintextKey);
        return InvokeBroker("protect", userWrapped);
    }

    public byte[] Unprotect(byte[] wrappedKey)
    {
        var userWrapped = InvokeBroker("unprotect", wrappedKey);
        return _userDpapi.Unprotect(userWrapped);
    }

    private byte[] InvokeBroker(string op, byte[] payload)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(2000);
        if (!IsPipeOwnedByLocalSystem(pipe))
        {
            throw new CryptographicException("Windows key broker pipe is not owned by LocalSystem.");
        }

        using var timeoutCts = new CancellationTokenSource(BrokerIoTimeout);
        var request = JsonSerializer.Serialize(new BrokerRequest(op, Convert.ToBase64String(payload)), SecurityJsonContext.Default.BrokerRequest);
        SecurityProtocol.WriteFrameAsync(pipe, request, timeoutCts.Token).GetAwaiter().GetResult();
        var responseJson = SecurityProtocol.ReadFrameAsync(pipe, timeoutCts.Token).GetAwaiter().GetResult();
        var response = JsonSerializer.Deserialize(responseJson, SecurityJsonContext.Default.BrokerResponse)
            ?? throw new CryptographicException("Empty response from Windows key broker.");
        if (!response.Ok || string.IsNullOrEmpty(response.PayloadBase64))
        {
            throw new CryptographicException($"Windows key broker rejected '{op}': {response.Error ?? "unknown"}");
        }
        return Convert.FromBase64String(response.PayloadBase64);
    }

    private static bool IsPipeOwnedByLocalSystem(NamedPipeClientStream pipe)
    {
        var result = GetSecurityInfo(
            pipe.SafePipeHandle,
            SeKernelObject,
            OwnerSecurityInformation,
            out var sidOwner,
            out _,
            out _,
            out _,
            out var securityDescriptor);
        try
        {
            if (result != 0 || sidOwner == IntPtr.Zero)
            {
                return false;
            }
            var ownerSid = new SecurityIdentifier(sidOwner);
            return ownerSid.IsWellKnown(WellKnownSidType.LocalSystemSid);
        }
        finally
        {
            if (securityDescriptor != IntPtr.Zero)
            {
                LocalFree(securityDescriptor);
            }
        }
    }
}

/// <summary>
/// SYSTEM-side elevation broker for Windows App-Bound key protection.
/// Launched via `v2Flux.exe --key-broker-service`.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsAppBoundBrokerServer
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const int MaxConcurrentClients = 8;
    private static readonly TimeSpan BrokerIoTimeout = TimeSpan.FromSeconds(5);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    internal static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        var allowedExePath = NormalizePath(Environment.ProcessPath);
        if (string.IsNullOrEmpty(allowedExePath))
        {
            return 1;
        }

        var pipeSecurity = CreatePipeSecurity();
        using var semaphore = new SemaphoreSlim(MaxConcurrentClients, MaxConcurrentClients);
        var activeClients = new List<Task>();
        NamedPipeServerStream? listeningPipe = null;
        try
        {
            // Claim the pipe name exclusively on startup so a non-privileged user
            // cannot pre-create or squat \\.\pipe\v2Flux.KeyBroker.
            listeningPipe = CreateServerPipe(pipeSecurity, firstInstance: true);
            while (!cancellationToken.IsCancellationRequested)
            {
                await listeningPipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                var connectedPipe = listeningPipe;
                listeningPipe = null;

                // Keep a listener alive continuously so there is no 0-instance squatting window.
                listeningPipe = CreateServerPipe(pipeSecurity, firstInstance: false);

                activeClients.RemoveAll(t => t.IsCompleted);
                if (!await semaphore.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                {
                    connectedPipe.Dispose();
                    continue;
                }

                activeClients.Add(HandleClientAsync(connectedPipe, allowedExePath, semaphore, cancellationToken));
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            listeningPipe?.Dispose();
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

    private static PipeSecurity CreatePipeSecurity()
    {
        var pipeSecurity = new PipeSecurity();
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        pipeSecurity.AddAccessRule(new PipeAccessRule(authenticatedUsers, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(systemSid, PipeAccessRights.FullControl, AccessControlType.Allow));
        return pipeSecurity;
    }

    private static NamedPipeServerStream CreateServerPipe(PipeSecurity pipeSecurity, bool firstInstance)
    {
        var options = PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None);
        return NamedPipeServerStreamAcl.Create(
            SecurityProtocol.WindowsPipeName,
            PipeDirection.InOut,
            MaxConcurrentClients,
            PipeTransmissionMode.Byte,
            options,
            0,
            0,
            pipeSecurity);
    }

    private static async Task HandleClientAsync(
        NamedPipeServerStream pipe,
        string allowedExePath,
        SemaphoreSlim semaphore,
        CancellationToken serverToken)
    {
        try
        {
            using var ioCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            ioCts.CancelAfter(BrokerIoTimeout);
            await HandleClientCoreAsync(pipe, allowedExePath, ioCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Keep broker alive on malformed or timed-out client connection.
        }
        finally
        {
            pipe.Dispose();
            semaphore.Release();
        }
    }

    private static async Task HandleClientCoreAsync(NamedPipeServerStream pipe, string allowedExePath, CancellationToken cancellationToken)
    {
        var callerPath = TryGetClientImagePath(pipe);
        if (callerPath is null || !string.Equals(NormalizePath(callerPath), allowedExePath, StringComparison.OrdinalIgnoreCase))
        {
            var denied = JsonSerializer.Serialize(new BrokerResponse(false, Error: "unauthorized-caller"), SecurityJsonContext.Default.BrokerResponse);
            await SecurityProtocol.WriteFrameAsync(pipe, denied, cancellationToken).ConfigureAwait(false);
            return;
        }

        var reqJson = await SecurityProtocol.ReadFrameAsync(pipe, cancellationToken).ConfigureAwait(false);
        var req = JsonSerializer.Deserialize(reqJson, SecurityJsonContext.Default.BrokerRequest);
        if (req is null || string.IsNullOrEmpty(req.PayloadBase64))
        {
            var invalid = JsonSerializer.Serialize(new BrokerResponse(false, Error: "invalid-request"), SecurityJsonContext.Default.BrokerResponse);
            await SecurityProtocol.WriteFrameAsync(pipe, invalid, cancellationToken).ConfigureAwait(false);
            return;
        }

        var payload = Convert.FromBase64String(req.PayloadBase64);
        var entropy = SHA256.HashData(Encoding.UTF8.GetBytes($"v2Flux.WinBroker.v1|{NormalizePath(callerPath)}"));
        byte[] result = req.Op switch
        {
            "protect" => ProtectedData.Protect(payload, entropy, DataProtectionScope.CurrentUser),
            "unprotect" => ProtectedData.Unprotect(payload, entropy, DataProtectionScope.CurrentUser),
            _ => throw new CryptographicException("Unsupported broker operation."),
        };

        var ok = JsonSerializer.Serialize(new BrokerResponse(true, Convert.ToBase64String(result)), SecurityJsonContext.Default.BrokerResponse);
        await SecurityProtocol.WriteFrameAsync(pipe, ok, cancellationToken).ConfigureAwait(false);
    }

    private static string? TryGetClientImagePath(NamedPipeServerStream pipe)
    {
        var handle = pipe.SafePipeHandle.DangerousGetHandle();
        if (!GetNamedPipeClientProcessId(handle, out var pid) || pid == 0)
        {
            return null;
        }
        var proc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (proc == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            var sb = new StringBuilder(1024);
            var size = (uint)sb.Capacity;
            return QueryFullProcessImageNameW(proc, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(proc);
        }
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }
        try
        {
            return Path.GetFullPath(path).ToLowerInvariant();
        }
        catch
        {
            return path.ToLowerInvariant();
        }
    }
}
