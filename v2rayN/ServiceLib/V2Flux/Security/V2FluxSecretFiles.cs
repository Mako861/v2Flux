#nullable enable
using System.Security.Cryptography;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Encrypts and decrypts sensitive custom profile files stored in guiConfigs/ using
/// AES-256-GCM with header "V2FXENC2" (8-byte magic + 12-byte nonce + 16-byte tag + ciphertext).
/// Legacy inputs are accepted only during migration or external import.
/// </summary>
public static class V2FluxSecretFiles
{
    private static ReadOnlySpan<byte> Magic => "V2FXENC2"u8;
    private static ReadOnlySpan<byte> LegacyMagic => "V2FXENC1"u8;
    private static byte[] FileAad(string path)
    {
        var name = Path.GetFileName(path);
        if (OperatingSystem.IsWindows()) name = name.ToUpperInvariant();
        return Encoding.UTF8.GetBytes("v2Flux.SecretFile.v2|" + name);
    }
    private const int HeaderSize = 8;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    public static bool IsEncryptedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length < HeaderSize + NonceSize + TagSize)
            {
                return false;
            }
            Span<byte> header = stackalloc byte[HeaderSize];
            return stream.Read(header) == HeaderSize && (header.SequenceEqual(Magic) || header.SequenceEqual(LegacyMagic));
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux profile header read failed: {ex.GetType().Name}");
            return false;
        }
    }

    public static void WriteEncryptedText(string path, string content, byte[]? fileKeyOverride = null)
    {
        var bytes = Encoding.UTF8.GetBytes(content ?? string.Empty);
        using var wipe = new BufferWiper(bytes);
        WriteEncryptedBytes(path, bytes, fileKeyOverride);
    }

    private static void WriteEncryptedBytes(string path, byte[] plaintext, byte[]? fileKeyOverride,
        byte[]? original = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            FileAclHelper.RestrictDirectoryToCurrentUser(dir);
        }

        var key = fileKeyOverride ?? MasterKeyStore.Default.GetFileEncryptionKey();
        try
        {
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            var ciphertext = new byte[plaintext.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, FileAad(path));

            var output = new byte[HeaderSize + NonceSize + TagSize + ciphertext.Length];
            Magic.CopyTo(output.AsSpan(0, HeaderSize));
            Buffer.BlockCopy(nonce, 0, output, HeaderSize, NonceSize);
            Buffer.BlockCopy(tag, 0, output, HeaderSize + NonceSize, TagSize);
            Buffer.BlockCopy(ciphertext, 0, output, HeaderSize + NonceSize + TagSize, ciphertext.Length);

            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                FileAclHelper.WriteAllBytesOwnerOnly(tmp, output);
                if (original is not null)
                {
                    // Verify the exact bytes on disk against the final file name before committing.
                    var check = Decode(path, File.ReadAllBytes(tmp), key, allowLegacy: false);
                    using var wipeCheck = new BufferWiper(check);
                    if (!check.AsSpan().SequenceEqual(plaintext))
                        throw new CryptographicException("Profile verification failed.");
                    var current = File.ReadAllBytes(path);
                    using var wipeCurrent = new BufferWiper(current);
                    if (!current.AsSpan().SequenceEqual(original))
                        throw new IOException("Profile changed during migration.");
                }
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); }
                catch (Exception cleanup) { Logging.SaveLog($"Profile staging cleanup failed: {cleanup.GetType().Name}"); }
                throw;
            }
        }
        finally
        {
            if (fileKeyOverride is null)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    public static void WriteEncryptedCopy(string sourcePath, string destPath, byte[]? fileKeyOverride = null)
    {
        var content = ReadAllText(sourcePath, fileKeyOverride);
        WriteEncryptedText(destPath, content, fileKeyOverride);
    }

    public static string ReadAllText(string path, byte[]? fileKeyOverride = null)
        => ReadCore(path, fileKeyOverride, !IsManagedPath(path, Utils.GetConfigPath()));

    internal static bool IsManagedPath(string path, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    internal static string ReadCore(string path, byte[]? fileKeyOverride, bool allowLegacy)
    {
        var raw = File.ReadAllBytes(path);
        using var wipeRaw = new BufferWiper(raw);
        var decoded = Decode(path, raw, fileKeyOverride, allowLegacy);
        using var wipeDecoded = new BufferWiper(decoded);
        return Encoding.UTF8.GetString(decoded);
    }

    private static byte[] Decode(string path, byte[] raw, byte[]? fileKeyOverride, bool allowLegacy)
    {
        var legacy = raw.AsSpan().StartsWith(LegacyMagic);
        if (raw.AsSpan().StartsWith(Magic) || (allowLegacy && legacy))
        {
            if (raw.Length < HeaderSize + NonceSize + TagSize)
                throw new CryptographicException("Truncated encrypted profile.");
            var key = fileKeyOverride ?? MasterKeyStore.Default.GetFileEncryptionKey();
            try
            {
                var nonce = raw.AsSpan(HeaderSize, NonceSize);
                var tag = raw.AsSpan(HeaderSize + NonceSize, TagSize);
                var ciphertext = raw.AsSpan(HeaderSize + NonceSize + TagSize);
                var plaintext = new byte[ciphertext.Length];
                try
                {
                    using var aes = new AesGcm(key, TagSize);
                    aes.Decrypt(nonce, ciphertext, tag, plaintext, legacy ? "v2Flux.SecretFile.v1"u8 : FileAad(path));
                    return plaintext;
                }
                catch
                {
                    CryptographicOperations.ZeroMemory(plaintext);
                    throw;
                }
            }
            finally
            {
                if (fileKeyOverride is null)
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
        }
        if (!allowLegacy || raw.AsSpan().StartsWith("V2FXENC"u8))
            throw new CryptographicException("Invalid or obsolete profile format.");
        return raw;
    }

    private static bool UpgradeProfile(string path, byte[]? key)
    {
        var raw = File.ReadAllBytes(path);
        using var wipeRaw = new BufferWiper(raw);
        var decoded = Decode(path, raw, key, allowLegacy: true);
        using var wipeDecoded = new BufferWiper(decoded);
        // After a crash the rename may have succeeded before SQLCipher recorded completion.
        // Only accept that file after authenticating the whole payload.
        if (raw.AsSpan().StartsWith(Magic)) return false;
        WriteEncryptedBytes(path, decoded, key, raw);
        return true;
    }

    private static bool IsProfileCandidate(string path, string directory)
    {
        if (!IsManagedPath(path, directory)) return false;
        var name = Path.GetFileName(path);
        if (name.StartsWith(Global.ConfigFileName, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(SecurityProtocol.KeyFileName, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("guiNDB.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals(Global.ClashMixinConfigFileName, StringComparison.OrdinalIgnoreCase))
            return false;

        // A redirected child directory must not route a migration outside guiConfigs.
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (string? item = path; item != null && !string.Equals(item, root, comparison); item = Path.GetDirectoryName(item))
            if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }

    /// <summary>
    /// Encrypts legacy plaintext custom profile files strictly inside <paramref name="configDir"/>
    /// in-place (atomic temp write + overwrite + ACL restriction) so no plaintext copy remains.
    /// External files outside <paramref name="configDir"/> are never modified.
    /// </summary>
    public static int MigrateLegacyProfileFiles(
        IEnumerable<string?> profileAddresses,
        string configDir,
        byte[]? fileKeyOverride = null)
    {
        return UpgradePending(configDir, LegacyCandidates(profileAddresses, configDir), fileKeyOverride, null);
    }

    internal static int MigrateLegacyProfileFiles(SQLiteConnection db, Func<IEnumerable<string?>> addresses,
        string configDir, byte[]? key = null)
    {
        // Snapshot the initial work list once inside SQLCipher. Retry only failed files.
        db.Execute("CREATE TABLE IF NOT EXISTS V2FluxProfileMigration (Name TEXT PRIMARY KEY)");
        if (db.ExecuteScalar<int>("SELECT COUNT(*) FROM V2FluxProfileMigration WHERE Name = ''") == 0)
        {
            var names = LegacyCandidates(addresses(), configDir);
            db.RunInTransaction(() =>
            {
                foreach (var name in names)
                    db.Execute("INSERT OR IGNORE INTO V2FluxProfileMigration (Name) VALUES (?)", name);
                db.Execute("INSERT OR IGNORE INTO V2FluxProfileMigration (Name) VALUES ('')");
            });
        }
        var pending = db.QueryScalars<string>("SELECT Name FROM V2FluxProfileMigration WHERE Name <> ''");
        return UpgradePending(configDir, pending, key,
            name => db.Execute("DELETE FROM V2FluxProfileMigration WHERE Name = ?", name));
    }

    private static string[] LegacyCandidates(IEnumerable<string?> profileAddresses, string configDir)
    {
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
        {
            return [];
        }

        var normalizedDir = Path.GetFullPath(configDir);
        if (!normalizedDir.EndsWith(Path.DirectorySeparatorChar))
        {
            normalizedDir += Path.DirectorySeparatorChar;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        var candidates = new List<string>();
        foreach (var address in profileAddresses)
        {
            if (string.IsNullOrWhiteSpace(address)) continue;
            try
            {
                var fullPath = Path.GetFullPath(address, normalizedDir);
                if (fullPath.StartsWith(normalizedDir, comparison) && seen.Add(fullPath))
                    candidates.Add(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                Logging.SaveLog($"V2Flux: invalid profile path ({ex.GetType().Name}).");
            }
        }

        // Include orphaned profiles but never unrelated JSON settings.
        foreach (var file in Directory.EnumerateFiles(normalizedDir, "*.json", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "D", out var id)
                && string.Equals(name, $"{id:D}.json", StringComparison.OrdinalIgnoreCase) && seen.Add(file))
                candidates.Add(file);
        }

        return candidates.Select(path => Path.GetRelativePath(normalizedDir, path)).ToArray();
    }

    private static int UpgradePending(string configDir, IEnumerable<string> names, byte[]? key, Action<string>? completed)
    {
        int count = 0;
        foreach (var name in names)
        {
            var path = Path.GetFullPath(name, Path.GetFullPath(configDir));
            try
            {
                if (IsProfileCandidate(path, configDir) && UpgradeProfile(path, key)) count++;
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A deleted profile must not authorize a future plaintext replacement.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Logging.SaveLog($"v2Flux: profile migration pending ({ex.GetType().Name}).");
                continue;
            }
            completed?.Invoke(name);
        }
        return count;
    }

    /// <summary>
    /// Deletes leftover top-level plaintext runtime configs in <paramref name="binConfigDir"/>
    /// without touching subdirectories such as v2flux-archive/.
    /// </summary>
    public static int CleanupLegacyPlaintextRuntimeFiles(string binConfigDir)
    {
        if (string.IsNullOrWhiteSpace(binConfigDir) || !Directory.Exists(binConfigDir))
        {
            return 0;
        }

        var deleted = 0;
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "config.json",
            "configPre.json",
            "config.json.bak",
            "configPre.json.bak",
        };

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(binConfigDir, "*", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"V2FluxSecretFiles: could not enumerate binConfigs: {ex.GetType().Name}");
            return 0;
        }

        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var isTarget = targets.Contains(name)
                || name.EndsWith(".candidate", StringComparison.OrdinalIgnoreCase)
                || (name.StartsWith("configSpeedtest", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            if (!isTarget)
            {
                continue;
            }
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"V2FluxSecretFiles: could not delete legacy runtime file: {ex.GetType().Name}");
            }
        }

        return deleted;
    }
}
