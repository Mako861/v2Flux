using System.Security.Cryptography;
using System.Text;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

public class V2FluxSecretFilesTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2flux-secret-files-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task EncryptsAndDecryptsCustomProfileJson()
    {
        var dir = CreateTempDir();
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var path = Path.Combine(dir, "custom.json");
            const string payload = """{"outbounds":[{"protocol":"vless","settings":{"id":"top-secret-id-abc"}}]}""";

            V2FluxSecretFiles.WriteEncryptedText(path, payload, key);

            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(path)).IsTrue();
            var raw = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(path));
            await Assert.That(raw.StartsWith("V2FXENC2", StringComparison.Ordinal)).IsTrue();
            await Assert.That(raw.Contains("top-secret-id-abc", StringComparison.Ordinal)).IsFalse();

            var decrypted = V2FluxSecretFiles.ReadAllText(path, key);
            await Assert.That(decrypted).IsEqualTo(payload);

            var wrongKey = RandomNumberGenerator.GetBytes(32);
            await Assert.That(() => V2FluxSecretFiles.ReadAllText(path, wrongKey)).Throws<CryptographicException>();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task UpgradesV1OnceAndRejectsRenamedOrPlaintextProfiles()
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, $"{Guid.NewGuid():D}.json");
            var other = Path.Combine(dir, "second.json");
            var key = RandomNumberGenerator.GetBytes(32);
            byte[] data = new byte[38];
            "V2FXENC1"u8.CopyTo(data);
            RandomNumberGenerator.Fill(data.AsSpan(8, 12));
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(data.AsSpan(8, 12), "{}"u8, data.AsSpan(36), data.AsSpan(20, 16), "v2Flux.SecretFile.v1"u8);
            File.WriteAllBytes(path, data);
            await Assert.That(() => V2FluxSecretFiles.ReadCore(path, key, false)).Throws<CryptographicException>();
            var dbPath = Path.Combine(dir, "test.db");
            var dbKey = $"x'{Convert.ToHexString(key)}'";
            var db = new ServiceLib.Helper.SQLiteHelper(dbPath, dbKey);
            db.CreateTable<ServiceLib.Models.Entities.ProfileItem>();
            var delayed = Path.Combine(dir, $"{Guid.NewGuid():D}.json");
            File.WriteAllText(delayed, "{}");
            try
            {
                using var held = File.Open(delayed, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                await Assert.That(db.MigrateProfilesOnce(dir, key)).IsEqualTo(1);
            }
            finally { await db.DisposeDbConnectionAsync(); }
            await Assert.That(V2FluxSecretFiles.ReadCore(path, key, false)).IsEqualTo("{}");
            File.Copy(path, other);
            await Assert.That(() => V2FluxSecretFiles.ReadCore(other, key, false)).Throws<CryptographicException>();
            File.WriteAllText(path, "{}");
            var restarted = new ServiceLib.Helper.SQLiteHelper(dbPath, dbKey);
            try
            {
                await Assert.That(restarted.MigrateProfilesOnce(dir, key)).IsEqualTo(1);
                await Assert.That(V2FluxSecretFiles.ReadCore(delayed, key, false)).IsEqualTo("{}");
                await Assert.That(restarted.MigrateProfilesOnce(dir, key)).IsEqualTo(0);
            }
            finally { await restarted.DisposeDbConnectionAsync(); }
            await Assert.That(() => V2FluxSecretFiles.ReadCore(path, key, false)).Throws<CryptographicException>();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task ReadsLegacyPlaintextFileTransparentlyAndEncryptsCopy()
    {
        var dir = CreateTempDir();
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var legacyPath = Path.Combine(dir, "legacy.json");
            var encryptedPath = Path.Combine(dir, "encrypted.json");
            const string payload = """{"outbounds":[{"protocol":"vmess","settings":{"id":"legacy-uuid-xyz"}}]}""";
            await File.WriteAllTextAsync(legacyPath, payload);

            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(legacyPath)).IsFalse();
            await Assert.That(V2FluxSecretFiles.ReadAllText(legacyPath, key)).IsEqualTo(payload);

            V2FluxSecretFiles.WriteEncryptedCopy(legacyPath, encryptedPath, key);
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(encryptedPath)).IsTrue();
            await Assert.That(V2FluxSecretFiles.ReadAllText(encryptedPath, key)).IsEqualTo(payload);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task MigratesLegacyPlaintextProfilesInPlaceAndSkipsExternalFiles()
    {
        var root = CreateTempDir();
        try
        {
            var configDir = Path.Combine(root, "guiConfigs");
            var externalDir = Path.Combine(root, "outside");
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(externalDir);

            var key = RandomNumberGenerator.GetBytes(32);
            var relFile = Path.Combine(configDir, "node-a.json");
            var absFile = Path.Combine(configDir, "node-b.json");
            var extFile = Path.Combine(externalDir, "external.json");

            const string payloadA = """{"outbounds":[{"protocol":"vless","settings":{"id":"secret-a"}}]}""";
            const string payloadB = """{"outbounds":[{"protocol":"trojan","settings":{"password":"secret-b"}}]}""";
            const string payloadExt = """{"outbounds":[{"protocol":"socks","settings":{"user":"keep-plain"}}]}""";

            await File.WriteAllTextAsync(relFile, payloadA);
            await File.WriteAllTextAsync(absFile, payloadB);
            await File.WriteAllTextAsync(extFile, payloadExt);

            var migrated = V2FluxSecretFiles.MigrateLegacyProfileFiles(
                ["node-a.json", absFile, extFile, "missing.json", "node-a.json"],
                configDir,
                key);

            await Assert.That(migrated).IsEqualTo(2);
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(relFile)).IsTrue();
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(absFile)).IsTrue();
            await Assert.That(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(relFile)).Contains("secret-a", StringComparison.Ordinal)).IsFalse();
            await Assert.That(Encoding.Latin1.GetString(await File.ReadAllBytesAsync(absFile)).Contains("secret-b", StringComparison.Ordinal)).IsFalse();
            await Assert.That(V2FluxSecretFiles.ReadAllText(relFile, key)).IsEqualTo(payloadA);
            await Assert.That(V2FluxSecretFiles.ReadAllText(absFile, key)).IsEqualTo(payloadB);

            // External file must remain untouched.
            await Assert.That(V2FluxSecretFiles.IsEncryptedFile(extFile)).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(extFile)).IsEqualTo(payloadExt);

            // Second run must be idempotent.
            var migratedAgain = V2FluxSecretFiles.MigrateLegacyProfileFiles(["node-a.json", absFile, extFile], configDir, key);
            await Assert.That(migratedAgain).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Test]
    public async Task CleansUpLegacyPlaintextRuntimeFilesAndPreservesArchive()
    {
        var binConfigDir = CreateTempDir();
        try
        {
            var archiveDir = Path.Combine(binConfigDir, "v2flux-archive");
            Directory.CreateDirectory(archiveDir);

            var toDelete = new[]
            {
                Path.Combine(binConfigDir, "config.json"),
                Path.Combine(binConfigDir, "configPre.json"),
                Path.Combine(binConfigDir, "config.json.bak"),
                Path.Combine(binConfigDir, "config.json.candidate"),
                Path.Combine(binConfigDir, "configSpeedtest_abc123.json"),
            };
            foreach (var file in toDelete)
            {
                await File.WriteAllTextAsync(file, """{"secret":"old"}""");
            }
            var archiveFile = Path.Combine(archiveDir, "latest-config.json");
            await File.WriteAllTextAsync(archiveFile, """{"masked":"***"}""");

            var deleted = V2FluxSecretFiles.CleanupLegacyPlaintextRuntimeFiles(binConfigDir);
            await Assert.That(deleted).IsEqualTo(toDelete.Length);
            foreach (var file in toDelete)
            {
                await Assert.That(File.Exists(file)).IsFalse();
            }
            await Assert.That(File.Exists(archiveFile)).IsTrue();
        }
        finally
        {
            Directory.Delete(binConfigDir, true);
        }
    }
}
