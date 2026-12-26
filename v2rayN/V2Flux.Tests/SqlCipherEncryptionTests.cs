using System.Security.Cryptography;
using System.Text;
using ServiceLib.Helper;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux.Security;
using SQLite;

namespace V2Flux.Tests;

public class SqlCipherEncryptionTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2flux-sqlcipher-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string NewHexKey() => $"x'{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}'";

    [Test]
    public async Task NewDatabaseIsEncryptedAndContainsNoPlaintextSecrets()
    {
        var dir = CreateTempDir();
        var dbPath = Path.Combine(dir, "encrypted.db");
        const string secretUuid = "super-secret-uuid-9f8e7d6c-5b4a";
        try
        {
            var key = NewHexKey();
            var helper = new SQLiteHelper(dbPath, key);
            helper.CreateTable<ProfileItem>();
            await helper.InsertAsync(new ProfileItem
            {
                IndexId = "p1",
                Remarks = "secret-server",
                Address = "vpn.example.com",
                Password = secretUuid
            });
            await helper.DisposeDbConnectionAsync();

            await Assert.That(SqlCipherMigrator.IsPlaintextSqliteFile(dbPath)).IsFalse();
            var rawBytes = await File.ReadAllBytesAsync(dbPath);
            var rawText = Encoding.Latin1.GetString(rawBytes);
            await Assert.That(rawText.Contains(secretUuid, StringComparison.Ordinal)).IsFalse();
            await Assert.That(rawText.Contains("vpn.example.com", StringComparison.Ordinal)).IsFalse();
            await Assert.That(rawText.StartsWith("SQLite format 3", StringComparison.Ordinal)).IsFalse();

            // Wrong key must fail to read sqlite_master.
            var wrongKey = NewHexKey();
            await Assert.That(() => new SQLiteHelper(dbPath, wrongKey)).Throws<Exception>();

            // Right key reads data back intact.
            var reopened = new SQLiteHelper(dbPath, key);
            var row = await reopened.TableAsync<ProfileItem>().Where(p => p.IndexId == "p1").FirstAsync();
            await Assert.That(row.Password).IsEqualTo(secretUuid);
            await reopened.DisposeDbConnectionAsync();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task LegacyPlaintextDatabaseMigratesInPlaceToSqlCipher()
    {
        var dir = CreateTempDir();
        var dbPath = Path.Combine(dir, "legacy.db");
        const string legacySecret = "legacy-secret-password-42";
        try
        {
            // Create a plaintext SQLite database without a key.
            SQLitePCL.Batteries_V2.Init();
            using (var plain = new SQLiteConnection(new SQLiteConnectionString(dbPath, storeDateTimeAsTicks: false)))
            {
                plain.CreateTable<ProfileItem>();
                plain.Insert(new ProfileItem
                {
                    IndexId = "legacy-1",
                    Remarks = "old-node",
                    Address = "old.example.com",
                    Password = legacySecret
                });
            }

            await Assert.That(SqlCipherMigrator.IsPlaintextSqliteFile(dbPath)).IsTrue();

            var key = NewHexKey();
            var helper = new SQLiteHelper(dbPath, key);
            var migrated = await helper.TableAsync<ProfileItem>().Where(p => p.IndexId == "legacy-1").FirstAsync();
            await Assert.That(migrated.Password).IsEqualTo(legacySecret);
            await helper.DisposeDbConnectionAsync();

            await Assert.That(SqlCipherMigrator.IsPlaintextSqliteFile(dbPath)).IsFalse();
            var rawText = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(dbPath));
            await Assert.That(rawText.Contains(legacySecret, StringComparison.Ordinal)).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
