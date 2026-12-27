using System.Security.Cryptography;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Encrypts and decrypts sensitive custom profile files stored in guiConfigs/ using
/// AES-256-GCM with header "V2FXENC1" (8-byte magic + 12-byte nonce + 16-byte tag + ciphertext).
/// Legacy plaintext files remain readable transparently.
/// </summary>
public static class V2FluxSecretFiles
{
    private static ReadOnlySpan<byte> Magic => "V2FXENC1"u8;
    private static ReadOnlySpan<byte> Aad => "v2Flux.SecretFile.v1"u8;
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
            return stream.Read(header) == HeaderSize && header.SequenceEqual(Magic);
        }
        catch
        {
            return false;
        }
    }

    public static void WriteEncryptedText(string path, string content, byte[]? fileKeyOverride = null)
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
            var plaintext = Encoding.UTF8.GetBytes(content ?? string.Empty);
            var nonce = RandomNumberGenerator.GetBytes(NonceSize);
            var tag = new byte[TagSize];
            var ciphertext = new byte[plaintext.Length];
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag, Aad);

            var output = new byte[HeaderSize + NonceSize + TagSize + ciphertext.Length];
            Magic.CopyTo(output.AsSpan(0, HeaderSize));
            Buffer.BlockCopy(nonce, 0, output, HeaderSize, NonceSize);
            Buffer.BlockCopy(tag, 0, output, HeaderSize + NonceSize, TagSize);
            Buffer.BlockCopy(ciphertext, 0, output, HeaderSize + NonceSize + TagSize, ciphertext.Length);

            var tmp = path + ".tmp";
            FileAclHelper.WriteAllBytesOwnerOnly(tmp, output);
            File.Move(tmp, path, overwrite: true);
            FileAclHelper.RestrictFileToCurrentUser(path);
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
    {
        var raw = File.ReadAllBytes(path);
        if (raw.Length >= HeaderSize + NonceSize + TagSize && raw.AsSpan(0, HeaderSize).SequenceEqual(Magic))
        {
            var key = fileKeyOverride ?? MasterKeyStore.Default.GetFileEncryptionKey();
            try
            {
                var nonce = raw.AsSpan(HeaderSize, NonceSize);
                var tag = raw.AsSpan(HeaderSize + NonceSize, TagSize);
                var ciphertext = raw.AsSpan(HeaderSize + NonceSize + TagSize);
                var plaintext = new byte[ciphertext.Length];
                using var aes = new AesGcm(key, TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext, Aad);
                return Encoding.UTF8.GetString(plaintext);
            }
            finally
            {
                if (fileKeyOverride is null)
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            }
        }
        return Encoding.UTF8.GetString(raw);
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
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
        {
            return 0;
        }

        var normalizedDir = Path.GetFullPath(configDir);
        if (!normalizedDir.EndsWith(Path.DirectorySeparatorChar))
        {
            normalizedDir += Path.DirectorySeparatorChar;
        }
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var migrated = 0;
        var seen = new HashSet<string>(comparer);

        foreach (var address in profileAddresses)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                continue;
            }
            string fullPath;
            try
            {
                fullPath = Path.IsPathRooted(address)
                    ? Path.GetFullPath(address)
                    : Path.GetFullPath(Path.Combine(normalizedDir, address));
            }
            catch
            {
                continue;
            }

            if (!fullPath.StartsWith(normalizedDir, comparison) || !seen.Add(fullPath))
            {
                continue;
            }
            if (!File.Exists(fullPath) || IsEncryptedFile(fullPath))
            {
                continue;
            }

            try
            {
                WriteEncryptedCopy(fullPath, fullPath, fileKeyOverride);
                migrated++;
            }
            catch (Exception ex)
            {
                Logging.SaveLog($"V2FluxSecretFiles: failed to migrate legacy profile file: {ex.GetType().Name}");
            }
        }

        // Also migrate orphaned app-generated {guid}.json files left inside guiConfigs/
        // even if they are no longer referenced by a DB row.
        try
        {
            foreach (var file in Directory.EnumerateFiles(normalizedDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                var stem = Path.GetFileNameWithoutExtension(name);
                if (!Guid.TryParseExact(stem, "D", out var id)
                    || !string.Equals(name, $"{id:D}.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var fullPath = Path.GetFullPath(file);
                if (!fullPath.StartsWith(normalizedDir, comparison) || !seen.Add(fullPath) || IsEncryptedFile(fullPath))
                {
                    continue;
                }
                try
                {
                    WriteEncryptedCopy(fullPath, fullPath, fileKeyOverride);
                    migrated++;
                }
                catch (Exception ex)
                {
                    Logging.SaveLog($"V2FluxSecretFiles: failed to migrate orphan profile file: {ex.GetType().Name}");
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"V2FluxSecretFiles: could not enumerate legacy profile files: {ex.GetType().Name}");
        }

        return migrated;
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
