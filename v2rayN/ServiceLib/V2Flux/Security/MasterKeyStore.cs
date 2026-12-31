#nullable enable
using System.Security.Cryptography;
using System.Text.Json;

namespace ServiceLib.V2Flux.Security;

internal static class ExternalMachineSalt
{
    internal static byte[] LoadOrCreate(string path, bool createIfMissing)
    {
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length == SecurityProtocol.MasterKeyLength)
            {
                return existing;
            }
            CryptographicOperations.ZeroMemory(existing);
            throw new CryptographicException("External machine salt file is corrupted or has invalid length.");
        }
        if (!createIfMissing)
        {
            throw new CryptographicException("External machine salt file is missing or invalid.");
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            FileAclHelper.EnsureOwnerOnlyDirectory(dir);
        }
        var fresh = RandomNumberGenerator.GetBytes(SecurityProtocol.MasterKeyLength);
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            FileAclHelper.WriteAllBytesOwnerOnly(tmp, fresh);
            File.Move(tmp, path, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(path);
            return fresh;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(fresh);
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* Best-effort temp cleanup. */ }
            throw;
        }
    }
}

/// <summary>
/// Manages the 32-byte v2Flux master key stored wrapped in guiConfigs/v2flux.key.
/// Supports automatic upgrade (re-wrap) when a stronger App-Bound protector becomes available.
/// </summary>
public sealed class MasterKeyStore
{
    private const string Tag = "MasterKeyStore";
    private static readonly Lazy<MasterKeyStore> _default = new(() => new MasterKeyStore(Utils.GetConfigPath(), BuildPlatformProtectors()));
    public static MasterKeyStore Default => _default.Value;

    private readonly string _keyFilePath;
    private readonly IReadOnlyList<IMasterKeyProtector> _protectors;
    private readonly object _lock = new();
    private byte[]? _cachedMasterKey;
    private int _tierLogged;

    public KeyProtectionTier ActiveTier { get; private set; }

    public MasterKeyStore(string configDirectory, IReadOnlyList<IMasterKeyProtector> protectors)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configDirectory);
        ArgumentNullException.ThrowIfNull(protectors);
        if (protectors.Count == 0)
        {
            throw new ArgumentException("At least one master key protector must be provided.", nameof(protectors));
        }
        _keyFilePath = Path.Combine(configDirectory, SecurityProtocol.KeyFileName);
        _protectors = protectors;
    }

    public byte[] GetMasterKeyBytes()
    {
        lock (_lock)
        {
            if (_cachedMasterKey is not null)
            {
                return (byte[])_cachedMasterKey.Clone();
            }

            var key = File.Exists(_keyFilePath)
                ? LoadAndMaybeUpgrade()
                : CreateAndPersist();

            _cachedMasterKey = key;
            if (Interlocked.Exchange(ref _tierLogged, 1) == 0)
            {
                Logging.SaveLog($"v2Flux security: master key tier={ActiveTier}");
            }
            return (byte[])key.Clone();
        }
    }

    /// <summary>
    /// Returns the SQLCipher raw hex key literal ("x'...'").
    /// </summary>
    public string GetSqlCipherKeyHex()
    {
        var key = GetMasterKeyBytes();
        try
        {
            return $"x'{Convert.ToHexString(key)}'";
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Returns a domain-separated 32-byte key for encrypting custom profile files in guiConfigs/.
    /// </summary>
    public byte[] GetFileEncryptionKey()
    {
        var master = GetMasterKeyBytes();
        try
        {
            return HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                master,
                32,
                salt: "v2Flux.FileStore.Salt.v1"u8.ToArray(),
                info: "v2Flux.CustomFiles.v1"u8.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(master);
        }
    }

    private byte[] CreateAndPersist()
    {
        var db = Path.Combine(Path.GetDirectoryName(_keyFilePath)!, "guiNDB.db");
        if (File.Exists(db) && new FileInfo(db).Length > 0 && !SqlCipherMigrator.IsPlaintextSqliteFile(db))
            throw new CryptographicException("Existing encrypted database requires its original key file.");
        var protector = SelectHighestAvailableProtector();
        var masterKey = RandomNumberGenerator.GetBytes(SecurityProtocol.MasterKeyLength);
        try
        {
            SaveEnvelope(masterKey, protector);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(masterKey);
            throw;
        }
        ActiveTier = protector.Tier;
        return masterKey;
    }

    private byte[] LoadAndMaybeUpgrade()
    {
        var json = File.ReadAllText(_keyFilePath);
        var envelope = JsonSerializer.Deserialize(json, SecurityJsonContext.Default.KeyEnvelope)
            ?? throw new CryptographicException("Invalid v2flux.key envelope.");
        if (envelope.Version != 1 || string.IsNullOrWhiteSpace(envelope.WrappedKeyBase64))
        {
            throw new CryptographicException("Unsupported v2flux.key envelope format.");
        }
        if (!string.Equals(envelope.AppBindingHash, SecurityProtocol.ComputeAppBindingHash(), StringComparison.Ordinal))
        {
            throw new CryptographicException("Master key application binding is missing or does not match.");
        }
        if (!Enum.TryParse<KeyProtectionTier>(envelope.Tier, ignoreCase: false, out var envelopeTier))
        {
            throw new CryptographicException($"Unknown key protection tier '{envelope.Tier}'.");
        }

        var envelopeProtector = _protectors.FirstOrDefault(p => p.Tier == envelopeTier)
            ?? throw new CryptographicException($"Key protector for tier '{envelopeTier}' is not available on this OS.");
        var wrapped = Convert.FromBase64String(envelope.WrappedKeyBase64);
        var masterKey = envelopeProtector.Unprotect(wrapped);
        if (masterKey.Length != SecurityProtocol.MasterKeyLength)
        {
            CryptographicOperations.ZeroMemory(masterKey);
            throw new CryptographicException("Unwrapped master key has unexpected length.");
        }
        ActiveTier = envelopeTier;

        // Upgrade silently if a stronger protector (e.g., App-Bound broker) is now available,
        // or re-wrap on the same tier when the envelope uses a legacy format (e.g., without SID binding).
        var highest = SelectHighestAvailableProtector();
        var shouldUpgradeTier = highest.Tier != envelopeTier && IsHigherPriority(highest.Tier, envelopeTier);
        var shouldRewrapSameTier = !shouldUpgradeTier && highest.Tier == envelopeTier && envelopeProtector.NeedsRewrap(wrapped);
        if (shouldUpgradeTier || shouldRewrapSameTier)
        {
            var target = shouldUpgradeTier ? highest : envelopeProtector;
            try
            {
                SaveEnvelope(masterKey, target);
                ActiveTier = target.Tier;
                Logging.SaveLog(shouldUpgradeTier
                    ? $"{Tag}: upgraded master key envelope {envelopeTier} -> {target.Tier}"
                    : $"{Tag}: rewrapped master key envelope on tier {target.Tier}");
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"{Tag}: skipped master key upgrade to {target.Tier}: {ex.GetType().Name}");
            }
        }
        return masterKey;
    }

    private bool IsHigherPriority(KeyProtectionTier candidate, KeyProtectionTier current)
    {
        var candidateIdx = IndexOfTier(candidate);
        var currentIdx = IndexOfTier(current);
        return candidateIdx >= 0 && currentIdx >= 0 && candidateIdx < currentIdx;
    }

    private int IndexOfTier(KeyProtectionTier tier)
    {
        for (var i = 0; i < _protectors.Count; i++)
        {
            if (_protectors[i].Tier == tier)
            {
                return i;
            }
        }
        return -1;
    }

    private IMasterKeyProtector SelectHighestAvailableProtector()
    {
        foreach (var protector in _protectors)
        {
            if (protector.IsAvailable)
            {
                return protector;
            }
        }
        throw new CryptographicException("No OS key protector is available on this platform.");
    }

    private void SaveEnvelope(byte[] masterKey, IMasterKeyProtector protector)
    {
        var dir = Path.GetDirectoryName(_keyFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            FileAclHelper.RestrictDirectoryToCurrentUser(dir);
        }

        var wrapped = protector.Protect(masterKey);
        var envelope = new KeyEnvelope(
            Version: 1,
            Tier: protector.Tier.ToString(),
            WrappedKeyBase64: Convert.ToBase64String(wrapped),
            AppBindingHash: SecurityProtocol.ComputeAppBindingHash());
        var json = JsonSerializer.Serialize(envelope, SecurityJsonContext.Default.KeyEnvelope);
        var tmp = $"{_keyFilePath}.{Guid.NewGuid():N}.tmp";
        var jsonBytes = Encoding.UTF8.GetBytes(json);
        using var wipeJson = new BufferWiper(jsonBytes);
        try
        {
            FileAclHelper.WriteAllBytesOwnerOnly(tmp, jsonBytes);
            File.Move(tmp, _keyFilePath, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(_keyFilePath);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* Best-effort temp cleanup. */ }
            throw;
        }
    }

    private static IReadOnlyList<IMasterKeyProtector> BuildPlatformProtectors()
    {
        if (OperatingSystem.IsWindows())
        {
            return [new WindowsAppBoundBrokerClient(), new WindowsDpapiProtector()];
        }
        if (OperatingSystem.IsMacOS())
        {
            return [new MacOsKeychainProtector(), new MacOsMachineFallbackProtector()];
        }
        if (OperatingSystem.IsLinux())
        {
            return [new LinuxAppBoundBrokerClient(), new LinuxSecretServiceProtector(), new LinuxMachineFallbackProtector()];
        }
        throw new PlatformNotSupportedException("Unsupported OS for v2Flux master key storage.");
    }
}
