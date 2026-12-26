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
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
                pipe.Connect(150);
                return pipe.IsConnected;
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
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut);
        pipe.Connect(2000);
        var request = JsonSerializer.Serialize(new BrokerRequest(op, Convert.ToBase64String(payload)), SecurityJsonContext.Default.BrokerRequest);
        SecurityProtocol.WriteFrame(pipe, request);
        var responseJson = SecurityProtocol.ReadFrame(pipe);
        var response = JsonSerializer.Deserialize(responseJson, SecurityJsonContext.Default.BrokerResponse)
            ?? throw new CryptographicException("Empty response from Windows key broker.");
        if (!response.Ok || string.IsNullOrEmpty(response.PayloadBase64))
        {
            throw new CryptographicException($"Windows key broker rejected '{op}': {response.Error ?? "unknown"}");
        }
        return Convert.FromBase64String(response.PayloadBase64);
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

        while (!cancellationToken.IsCancellationRequested)
        {
            var pipeSecurity = new PipeSecurity();
            var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
            var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            pipeSecurity.AddAccessRule(new PipeAccessRule(authenticatedUsers, PipeAccessRights.ReadWrite, AccessControlType.Allow));
            pipeSecurity.AddAccessRule(new PipeAccessRule(systemSid, PipeAccessRights.FullControl, AccessControlType.Allow));

            using var pipe = NamedPipeServerStreamAcl.Create(
                SecurityProtocol.WindowsPipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                pipeSecurity);

            try
            {
                await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                HandleClient(pipe, allowedExePath);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep broker alive on malformed client connection.
            }
        }
        return 0;
    }

    private static void HandleClient(NamedPipeServerStream pipe, string allowedExePath)
    {
        var callerPath = TryGetClientImagePath(pipe);
        if (callerPath is null || !string.Equals(NormalizePath(callerPath), allowedExePath, StringComparison.OrdinalIgnoreCase))
        {
            SecurityProtocol.WriteFrame(pipe, JsonSerializer.Serialize(new BrokerResponse(false, Error: "unauthorized-caller"), SecurityJsonContext.Default.BrokerResponse));
            return;
        }

        var reqJson = SecurityProtocol.ReadFrame(pipe);
        var req = JsonSerializer.Deserialize(reqJson, SecurityJsonContext.Default.BrokerRequest);
        if (req is null || string.IsNullOrEmpty(req.PayloadBase64))
        {
            SecurityProtocol.WriteFrame(pipe, JsonSerializer.Serialize(new BrokerResponse(false, Error: "invalid-request"), SecurityJsonContext.Default.BrokerResponse));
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

        SecurityProtocol.WriteFrame(pipe, JsonSerializer.Serialize(new BrokerResponse(true, Convert.ToBase64String(result)), SecurityJsonContext.Default.BrokerResponse));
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
