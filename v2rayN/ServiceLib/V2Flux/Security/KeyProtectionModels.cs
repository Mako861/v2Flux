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
}

internal static class SecurityProtocol
{
    internal const string KeyFileName = "v2flux.key";
    internal const string BrokerCliArg = "--key-broker-service";
    internal const string WindowsPipeName = "v2Flux.KeyBroker";
    internal const string LinuxBrokerSocketPath = "/run/v2flux/keybroker.sock";
    internal const string LinuxBrokerKeyPath = "/var/lib/v2flux/broker.key";
    internal const string MacKeychainService = "org.v2flux.storage.kek";
    internal const string LinuxSecretApp = "v2Flux";
    internal const string LinuxSecretScope = "storage-kek";
    internal const int MasterKeyLength = 32;
    internal const int MaxBrokerFrameBytes = 64 * 1024;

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
    {
        var identity = $"{domain}|{GetNormalizedExecutablePath()}";
        return System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity));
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
        using var aes = new System.Security.Cryptography.AesGcm(key, 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, aad);
        return plaintext;
    }

    internal static void WriteFrame(Stream stream, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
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
        ReadExact(stream, payload);
        return Encoding.UTF8.GetString(payload);
    }

    internal static async Task WriteFrameAsync(Stream stream, string json, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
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
