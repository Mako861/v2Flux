#nullable enable
using System.Text.Json.Serialization;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Protection level applied to the local v2Flux master key envelope (v2flux.key).
/// </summary>
public enum KeyProtectionTier
{
    WindowsAppBoundService,
    WindowsUserDpapi,
    MacOsKeychainAppBound,
    MacOsMachineFallback,
    LinuxAppBoundBroker,
    LinuxSecretService,
    LinuxMachineFallback,
}

/// <summary>
/// Serialized envelope stored in guiConfigs/v2flux.key. Contains only wrapped key
/// material and non-secret metadata – never the plaintext master key.
/// </summary>
public sealed record KeyEnvelope(
    int Version,
    string Tier,
    string WrappedKeyBase64,
    string? SaltBase64 = null,
    string? AppBindingHash = null);

/// <summary>
/// Wraps and unwraps the 32-byte v2Flux master key using OS-bound mechanisms.
/// </summary>
public interface IMasterKeyProtector
{
    KeyProtectionTier Tier { get; }
    bool IsAvailable { get; }
    byte[] Protect(byte[] plaintextKey);
    byte[] Unprotect(byte[] wrappedKey);
    bool NeedsRewrap(byte[] wrappedKey) => false;
}

// Use only for owned buffers. A using declaration also clears them on exception.
internal readonly struct BufferWiper(byte[] bytes) : IDisposable
{
    public void Dispose() => System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
}

internal static class SecurityProtocol
{
    private static long _nextBrokerReport;

    // Untrusted IPC can fail in bursts. Do not log request data or exception messages.
    internal static void ReportBrokerFailure(string stage, Exception error)
    {
        long now = Environment.TickCount64;
        long next = Volatile.Read(ref _nextBrokerReport);
        if (now >= next && Interlocked.CompareExchange(ref _nextBrokerReport, now + 30_000, next) == next)
            Logging.SaveLog($"v2Flux broker {stage} failed: {error.GetType().Name}");
    }

    internal const string KeyFileName = "v2flux.key";
    internal const string BrokerCliArg = "--key-broker-service";
    internal const string WindowsPipeName = "v2Flux.KeyBroker";
    internal const string LinuxBrokerSocketPath = "/run/v2flux/keybroker.sock";
    internal const string LinuxBrokerKeyPath = "/var/lib/v2flux/broker.key";
    internal const string MacKeychainService = "org.v2flux.storage.kek";
    internal const string MacBundleIdentifier = "com.v2flux.desktop";
    internal const string LinuxSecretApp = "v2Flux";
    internal const string LinuxSecretScope = "storage-kek";
    internal const int MasterKeyLength = 32;
    internal const int MaxBrokerFrameBytes = 64 * 1024;

    internal static bool IsMacOsAppTranslocated(string? processPath = null)
    {
        var path = processPath ?? Environment.ProcessPath;
        return !string.IsNullOrEmpty(path)
            && path.Contains("/AppTranslocation/", StringComparison.OrdinalIgnoreCase);
    }

    internal static string GetNormalizedExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return AppContext.BaseDirectory;
        }
        try
        {
            path = Path.GetFullPath(path);
        }
        catch
        {
            // Keep original path if normalization fails.
        }
        return OperatingSystem.IsWindows() ? path.ToLowerInvariant() : path;
    }

    internal static byte[] ComputeAppBindingEntropy(string domain)
        => ComputeAppBindingEntropy(domain, OperatingSystem.IsMacOS());

    internal static byte[] ComputeAppBindingEntropy(string domain, bool isMacOs, string? executablePath = null)
    {
        // On macOS, App Translocation runs the app from a randomized path under
        // /private/var/folders/.../AppTranslocation/<UUID>/. Bind to the stable
        // bundle identifier instead so moving v2Flux.app to /Applications keeps
        // the encrypted DB and key readable.
        var identity = isMacOs
            ? $"{domain}|{MacBundleIdentifier}"
            : $"{domain}|{executablePath ?? GetNormalizedExecutablePath()}";
        return System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity));
    }

    internal static byte[] DecodeStoreKey(string encoded)
    {
        var key = new byte[32];
        if (Convert.TryFromBase64String(encoded, key, out var length) && length == key.Length)
            return key;

        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        Logging.SaveLog("v2Flux key store entry has invalid encoding or length.");
        throw new System.Security.Cryptography.CryptographicException("Invalid key store entry.");
    }

    internal static byte[] WindowsBrokerEntropy(string normalizedPath, string? sid)
    {
        var binding = sid is null ? $"v2Flux.WinBroker.v1|{normalizedPath}"
            : $"v2Flux.WinBroker.v2|{sid}|{normalizedPath}";
        return System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(binding));
    }

    internal static string ComputeAppBindingHash()
    {
        var digest = ComputeAppBindingEntropy("v2Flux.AppBinding.v1");
        return Convert.ToHexString(digest);
    }

    internal static byte[] AesGcmWrap(byte[] key, byte[] plaintext, byte[] aad)
    {
        var nonce = System.Security.Cryptography.RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[plaintext.Length];
        using var aes = new System.Security.Cryptography.AesGcm(key, tag.Length);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, aad);
        var output = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, output, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, output, nonce.Length + tag.Length, ciphertext.Length);
        return output;
    }

    internal static byte[] AesGcmUnwrap(byte[] key, byte[] wrapped, byte[] aad)
    {
        if (wrapped.Length < 12 + 16)
        {
            throw new CryptographicException("Wrapped key payload is truncated.");
        }
        var nonce = wrapped.AsSpan(0, 12);
        var tag = wrapped.AsSpan(12, 16);
        var ciphertext = wrapped.AsSpan(28);
        var plaintext = new byte[ciphertext.Length];
        try
        {
            using var aes = new System.Security.Cryptography.AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
            return plaintext;
        }
        catch
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    internal static void WriteFrame(Stream stream, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        using var wipeBytes = new BufferWiper(bytes);
        if (bytes.Length > MaxBrokerFrameBytes)
        {
            throw new InvalidOperationException("Broker message exceeds maximum allowed size.");
        }
        Span<byte> lenBuf = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);
        stream.Write(lenBuf);
        stream.Write(bytes);
        stream.Flush();
    }

    internal static string ReadFrame(Stream stream)
    {
        Span<byte> lenBuf = stackalloc byte[4];
        ReadExact(stream, lenBuf);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (length <= 0 || length > MaxBrokerFrameBytes)
        {
            throw new InvalidDataException("Invalid broker frame length.");
        }
        var payload = new byte[length];
        using var wipePayload = new BufferWiper(payload);
        ReadExact(stream, payload);
        return Encoding.UTF8.GetString(payload);
    }

    internal static async Task WriteFrameAsync(Stream stream, string json, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        using var wipeBytes = new BufferWiper(bytes);
        if (bytes.Length > MaxBrokerFrameBytes)
        {
            throw new InvalidOperationException("Broker message exceeds maximum allowed size.");
        }
        var lenBuf = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(lenBuf, bytes.Length);
        await stream.WriteAsync(lenBuf, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<string> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var lenBuf = new byte[4];
        await ReadExactAsync(stream, lenBuf, cancellationToken).ConfigureAwait(false);
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (length <= 0 || length > MaxBrokerFrameBytes)
        {
            throw new InvalidDataException("Invalid broker frame length.");
        }
        var payload = new byte[length];
        using var wipePayload = new BufferWiper(payload);
        await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        return Encoding.UTF8.GetString(payload);
    }

    private static async Task ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read <= 0)
            {
                throw new EndOfStreamException("Broker stream closed unexpectedly.");
            }
            offset += read;
        }
    }

    private static void ReadExact(Stream stream, Span<byte> buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer[offset..]);
            if (read <= 0)
            {
                throw new EndOfStreamException("Broker stream closed unexpectedly.");
            }
            offset += read;
        }
    }
}

internal sealed record BrokerRequest(string Op, string PayloadBase64);

internal sealed record BrokerResponse(bool Ok, string? PayloadBase64 = null, string? Error = null);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(KeyEnvelope))]
[JsonSerializable(typeof(BrokerRequest))]
[JsonSerializable(typeof(BrokerResponse))]
internal sealed partial class SecurityJsonContext : JsonSerializerContext;
