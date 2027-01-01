#nullable enable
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
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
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
        using var wipe = new BufferWiper(userWrapped);
        return InvokeBroker("protect-v2", userWrapped);
    }

    public bool NeedsRewrap(byte[] wrappedKey)
        => !wrappedKey.AsSpan().StartsWith("V2FXSID2"u8);

    public byte[] Unprotect(byte[] wrappedKey)
    {
        var userWrapped = InvokeBroker("unprotect", wrappedKey);
        using var wipe = new BufferWiper(userWrapped);
        return _userDpapi.Unprotect(userWrapped);
    }

    private byte[] InvokeBroker(string op, byte[] payload)
    {
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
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
                try
                {
                    await listeningPipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (IOException ex)
                {
                    SecurityProtocol.ReportBrokerFailure("accept", ex);
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    var replacement = await CreateNextListeningPipeAsync(pipeSecurity, cancellationToken).ConfigureAwait(false);
                    listeningPipe.Dispose();
                    listeningPipe = replacement;
                    continue;
                }
                var connectedPipe = listeningPipe;
                listeningPipe = null;

                activeClients.RemoveAll(t => t.IsCompleted);
                if (!await semaphore.WaitAsync(0, cancellationToken).ConfigureAwait(false))
                {
                    connectedPipe.Dispose();
                    listeningPipe = await CreateNextListeningPipeAsync(pipeSecurity, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // Keep a listener alive continuously so there is no 0-instance squatting window.
                try
                {
                    listeningPipe = CreateServerPipe(pipeSecurity, firstInstance: false);
                }
                catch (IOException ex)
                {
                    SecurityProtocol.ReportBrokerFailure("listen", ex);
                    connectedPipe.Dispose();
                    semaphore.Release();
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                    listeningPipe = await CreateNextListeningPipeAsync(pipeSecurity, cancellationToken).ConfigureAwait(false);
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

    private static async Task<NamedPipeServerStream> CreateNextListeningPipeAsync(PipeSecurity pipeSecurity, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return CreateServerPipe(pipeSecurity, firstInstance: false);
            }
            catch (IOException ex)
            {
                SecurityProtocol.ReportBrokerFailure("listen", ex);
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }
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
        // Allow one listening pipe in addition to MaxConcurrentClients active handlers.
        return NamedPipeServerStreamAcl.Create(
            SecurityProtocol.WindowsPipeName,
            PipeDirection.InOut,
            MaxConcurrentClients + 1,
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
        catch (OperationCanceledException) when (serverToken.IsCancellationRequested)
        {
            // Expected on service shutdown.
        }
        catch (Exception ex)
        {
            SecurityProtocol.ReportBrokerFailure("client", ex);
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
        using var wipePayload = new BufferWiper(payload);
        // Read the identity from the accepted pipe, never from request data.
        string? sid = null;
        pipe.RunAsClient(() =>
        {
            using var caller = WindowsIdentity.GetCurrent(ifImpersonating: true);
            sid = caller?.User?.Value;
        });
        if (string.IsNullOrEmpty(sid)) throw new CryptographicException("Missing broker client identity.");
        // The impersonation scope has ended. DPAPI runs under the service identity.
        var result = Transform(req.Op, payload, NormalizePath(callerPath), sid);

        using var wipeResult = new BufferWiper(result);
        var ok = JsonSerializer.Serialize(new BrokerResponse(true, Convert.ToBase64String(result)), SecurityJsonContext.Default.BrokerResponse);
        await SecurityProtocol.WriteFrameAsync(pipe, ok, cancellationToken).ConfigureAwait(false);
    }

    internal static byte[] Transform(string op, byte[] payload, string path, string sid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sid);
        var entropy = SecurityProtocol.WindowsBrokerEntropy(path, sid);
        ReadOnlySpan<byte> prefix = "V2FXSID2"u8;
        if (op is "protect" or "protect-v2")
        {
            var blob = ProtectedData.Protect(payload, entropy, DataProtectionScope.CurrentUser);
            return [.. prefix, .. blob];
        }
        if (op != "unprotect") throw new CryptographicException("Unsupported broker operation.");
        if (payload.AsSpan().StartsWith(prefix))
        {
            return ProtectedData.Unprotect(payload[prefix.Length..], entropy, DataProtectionScope.CurrentUser);
        }
        // Only unversioned DPAPI blobs use the legacy application-only binding.
        return ProtectedData.Unprotect(payload, SecurityProtocol.WindowsBrokerEntropy(path, null), DataProtectionScope.CurrentUser);
    }

    private static string? TryGetClientImagePath(NamedPipeServerStream pipe)
    {
        uint pid = 0;
        var addedRef = false;
        try
        {
            pipe.SafePipeHandle.DangerousAddRef(ref addedRef);
            var handle = pipe.SafePipeHandle.DangerousGetHandle();
            if (!GetNamedPipeClientProcessId(handle, out pid) || pid == 0)
            {
                return null;
            }
        }
        finally
        {
            if (addedRef)
            {
                pipe.SafePipeHandle.DangerousRelease();
            }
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
