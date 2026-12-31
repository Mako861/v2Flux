using System.IO.Compression;
using AmazTool;
using System.Security.Cryptography;
using System.Text;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Helper;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux.Security;
using SQLite;

namespace V2Flux.Tests;

public class UpgradeFileTransactionTests
{
    [Test]
    public async Task InstallsPreparedPackageAndPreservesExistingCore()
    {
        var root = Path.Combine(Path.GetTempPath(), "v2flux-upgrade-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var updater = Path.Combine(root, "AmazTool.exe");
            File.WriteAllText(updater, "old updater");
            File.WriteAllText(Path.Combine(root, "app.dll"), "old app");
            Directory.CreateDirectory(Path.Combine(root, "bin"));
            File.WriteAllText(Path.Combine(root, "bin", "core.exe"), "user core");
            using var stream = CreatePackage(("AmazTool.exe", "new updater"), ("app.dll", "new app"), ("bin/core.exe", "packaged core"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var stopped = false;

            UpgradeFileTransaction.Apply(archive, root, updater, () => stopped = true);

            await Assert.That(stopped).IsTrue();
            await Assert.That(File.ReadAllText(updater)).IsEqualTo("new updater");
            await Assert.That(File.ReadAllText(updater + ".tmp")).IsEqualTo("old updater");
            await Assert.That(File.ReadAllText(Path.Combine(root, "app.dll"))).IsEqualTo("new app");
            await Assert.That(File.ReadAllText(Path.Combine(root, "bin", "core.exe"))).IsEqualTo("user core");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task FailedReplacementRestoresAllPreviouslyReplacedFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "v2flux-upgrade-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var updater = Path.Combine(root, "AmazTool.exe");
            File.WriteAllText(updater, "old updater");
            File.WriteAllText(Path.Combine(root, "app.dll"), "old app");
            using var stream = CreatePackage(("AmazTool.exe", "new updater"), ("app.dll", "new app"), ("blocked.dll", "blocked"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            await Assert.That(() => UpgradeFileTransaction.Apply(archive, root, updater,
                () => Directory.CreateDirectory(Path.Combine(root, "blocked.dll")))).Throws<IOException>();

            await Assert.That(File.ReadAllText(updater)).IsEqualTo("old updater");
            await Assert.That(File.Exists(updater + ".tmp")).IsFalse();
            await Assert.That(File.ReadAllText(Path.Combine(root, "app.dll"))).IsEqualTo("old app");
            await Assert.That(Directory.GetDirectories(root, ".v2flux-upgrade-*")).IsEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task UpgradeAndTwoStartsPreserveSettingsSubscriptionsAndProfiles(bool encryptedDb)
    {
        SQLitePCL.Batteries_V2.Init();
        var root = Directory.CreateTempSubdirectory("v2flux-upgrade-").FullName;
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "guiConfigs")).FullName;
            var updater = Path.Combine(root, "AmazTool.exe");
            File.WriteAllText(updater, "old updater");
            var cfg = Path.Combine(dir, "guiNConfig.json");
            var dbPath = Path.Combine(dir, "guiNDB.db");
            const string settings = """{"IndexId":"p1","SubIndexId":"s1","UiItem":{"CurrentLanguage":"en-US"},"V2FluxItem":{"KillSwitchEnabled":true,"UserRulesText":"DOMAIN,example.org,DIRECT","GlobalRulesDefaultSeeded":true,"GlobalRulesText":""}}""";
            File.WriteAllText(cfg, settings);
            MasterKeyStore OpenStore() => new(dir, [new MasterKeyStoreTests.FakeProtector(KeyProtectionTier.LinuxMachineFallback, true, 0x55)]);
            var old = OpenStore();
            var key = old.GetFileEncryptionKey();
            var envelope = File.ReadAllBytes(Path.Combine(dir, "v2flux.key"));
            var oldFile = Path.Combine(dir, "old.json");
            var plainFile = Path.Combine(dir, "old-outbound.json");
            const string payload = """{"remarks":"Профиль №1","outbounds":[]}""";
            var bytes = Encoding.UTF8.GetBytes(payload);
            byte[] data = new byte[36 + bytes.Length];
            "V2FXENC1"u8.CopyTo(data);
            RandomNumberGenerator.Fill(data.AsSpan(8, 12));
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(data.AsSpan(8, 12), bytes, data.AsSpan(36), data.AsSpan(20, 16), "v2Flux.SecretFile.v1"u8);
            File.WriteAllBytes(oldFile, data);
            File.WriteAllText(plainFile, payload);
            using (var db = new SQLiteConnection(new SQLiteConnectionString(dbPath, false,
                       key: encryptedDb ? old.GetSqlCipherKeyHex() : null)))
            {
                // Recreate a pre-RemarksUserSet/AutoUpdateIntervalUserSet table, including an opaque future/extension column.
                db.Execute("CREATE TABLE SubItem (Id TEXT PRIMARY KEY, Url TEXT, Remarks TEXT, Sort INTEGER, AutoUpdateInterval INTEGER, IsV2FluxManaged INTEGER, Extra TEXT)");
                db.Execute("INSERT INTO SubItem VALUES (?, ?, ?, 5, 60, 1, 'keep')", "s1", "https://example.invalid/list", "Моя подписка");
                db.CreateTable<ProfileItem>();
                db.Insert(new ProfileItem { IndexId = "p1", Subid = "s1", ConfigType = EConfigType.Custom, Address = "old.json", IsV2FluxManaged = true });
                db.Insert(new ProfileItem { IndexId = "p2", Subid = "s1", ConfigType = EConfigType.Outbound, Address = plainFile });
                db.Insert(new ProfileItem { IndexId = "p3", ConfigType = EConfigType.VMess, Address = "example.invalid", Password = "test-value" });
                db.Execute("CREATE TABLE ExtraUserData (id INTEGER PRIMARY KEY, payload BLOB)");
                db.Execute("INSERT INTO ExtraUserData VALUES (1, X'0001FF')");
                db.Execute("PRAGMA user_version=73");
                db.Execute("PRAGMA application_id=456");
            }

            using var stream = CreatePackage(("AmazTool.exe", "new updater"), ("app.dll", "new app"));
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            UpgradeFileTransaction.Apply(archive, root, updater, () => { });
            for (int start = 0; start < 2; start++)
            {
                var store = OpenStore();
                var loaded = ConfigTextHandler.LoadConfig(cfg)!;
                await Assert.That(loaded.IndexId).IsEqualTo("p1");
                await Assert.That(loaded.SubIndexId).IsEqualTo("s1");
                await Assert.That(loaded.UiItem.CurrentLanguage).IsEqualTo("en-US");
                await Assert.That(loaded.V2FluxItem.KillSwitchEnabled).IsTrue();
                await Assert.That(loaded.V2FluxItem.UserRulesText).IsEqualTo("DOMAIN,example.org,DIRECT");
                await Assert.That(loaded.V2FluxItem.GlobalRulesText).IsEqualTo("");
                var db = new SQLiteHelper(dbPath, store.GetSqlCipherKeyHex());
                try
                {
                    db.EnsureSubscriptionSchema();
                    db.CreateTable<ProfileItem>();
                    db.MigrateV2FluxManagedFlag();
                    await Assert.That(db.MigrateProfilesOnce(dir, store.GetFileEncryptionKey())).IsEqualTo(start == 0 ? 2 : 0);
                }
                finally { await db.DisposeDbConnectionAsync(); }

                using var check = new SQLiteConnection(new SQLiteConnectionString(dbPath, false, key: store.GetSqlCipherKeyHex()));
                var sub = check.Table<SubItem>().Single();
                await Assert.That(sub.Id).IsEqualTo(loaded.SubIndexId);
                await Assert.That(sub.Url).IsEqualTo("https://example.invalid/list");
                await Assert.That(sub.Remarks).IsEqualTo("Моя подписка");
                await Assert.That(sub.Sort).IsEqualTo(5);
                await Assert.That(check.ExecuteScalar<string>("SELECT Extra FROM SubItem")).IsEqualTo("keep");
                await Assert.That(ServiceLib.V2Flux.SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(sub, "New title")).IsEqualTo(start != 0);
                await Assert.That(sub.AutoUpdateInterval).IsEqualTo(60);
                await Assert.That(sub.AutoUpdateIntervalUserSet).IsEqualTo(start == 0);
                await Assert.That(ServiceLib.V2Flux.SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(sub, 120)).IsEqualTo(start != 0);
                if (start == 0) check.Execute("UPDATE SubItem SET RemarksUserSet = 0, AutoUpdateIntervalUserSet = 0");
                await Assert.That(sub.IsV2FluxManaged).IsTrue();
                var nodes = check.Table<ProfileItem>().ToList();
                await Assert.That(nodes.Count).IsEqualTo(3);
                await Assert.That(nodes.Single(x => x.IndexId == loaded.IndexId).Subid).IsEqualTo(sub.Id);
                await Assert.That(nodes.Single(x => x.IndexId == "p3").Password).IsEqualTo("test-value");
                await Assert.That(check.ExecuteScalar<string>("SELECT hex(payload) FROM ExtraUserData")).IsEqualTo("0001FF");
                await Assert.That(check.ExecuteScalar<int>("PRAGMA user_version")).IsEqualTo(73);
                await Assert.That(check.ExecuteScalar<int>("PRAGMA application_id")).IsEqualTo(456);
                foreach (var file in new[] { oldFile, plainFile })
                    await Assert.That(V2FluxSecretFiles.ReadCore(file, key, false)).IsEqualTo(payload);
                await Assert.That(File.ReadAllText(cfg)).IsEqualTo(settings);
                await Assert.That(File.ReadAllBytes(Path.Combine(dir, "v2flux.key")).SequenceEqual(envelope)).IsTrue();
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Test]
    public async Task CorruptSettingsAndMissingKeyDoNotTriggerFreshInstall()
    {
        var dir = Directory.CreateTempSubdirectory("v2flux-invalid-").FullName;
        try
        {
            var cfg = Path.Combine(dir, "guiNConfig.json");
            File.WriteAllText(cfg, "{");
            await Assert.That(ConfigTextHandler.LoadConfig(cfg)).IsNull();
            await Assert.That(File.ReadAllText(cfg)).IsEqualTo("{");
            var dbPath = Path.Combine(dir, "guiNDB.db");
            var original = RandomNumberGenerator.GetBytes(64);
            File.WriteAllBytes(dbPath, original);
            var store = new MasterKeyStore(dir, [new MasterKeyStoreTests.FakeProtector(KeyProtectionTier.LinuxMachineFallback, true, 0x55)]);
            await Assert.That(() => store.GetMasterKeyBytes()).Throws<CryptographicException>();
            await Assert.That(File.Exists(Path.Combine(dir, "v2flux.key"))).IsFalse();
            await Assert.That(File.ReadAllBytes(dbPath).SequenceEqual(original)).IsTrue();
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task BusyWalIsRetainedAndLastCommitSurvivesRetry()
    {
        SQLitePCL.Batteries_V2.Init();
        var dir = Directory.CreateTempSubdirectory("v2flux-wal-").FullName;
        try
        {
            var path = Path.Combine(dir, "guiNDB.db");
            var key = $"x'{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}'";
            using (var db = new SQLiteConnection(new SQLiteConnectionString(path, false)))
            {
                db.EnableWriteAheadLogging();
                db.Execute("CREATE TABLE Latest (value INTEGER)");
                db.Execute("INSERT INTO Latest VALUES (42)");
                var deferred = false;
                try { SqlCipherMigrator.EnsureEncrypted(path, key); }
                catch (Exception ex) when (ex is SQLiteException or IOException) { deferred = true; }
                await Assert.That(deferred).IsTrue();
                await Assert.That(File.Exists(path + "-wal")).IsTrue();
                await Assert.That(db.ExecuteScalar<int>("SELECT value FROM Latest")).IsEqualTo(42);
            }
            await Assert.That(SqlCipherMigrator.EnsureEncrypted(path, key)).IsTrue();
            using var check = new SQLiteConnection(new SQLiteConnectionString(path, false, key: key));
            await Assert.That(check.ExecuteScalar<int>("SELECT value FROM Latest")).IsEqualTo(42);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task EncryptedWalDatabasePreservesLatestCommitOnReopen()
    {
        SQLitePCL.Batteries_V2.Init();
        var dir = Directory.CreateTempSubdirectory("v2flux-enc-wal-").FullName;
        try
        {
            var path = Path.Combine(dir, "guiNDB.db");
            var key = $"x'{Convert.ToHexString(RandomNumberGenerator.GetBytes(32))}'";
            using (var db = new SQLiteConnection(new SQLiteConnectionString(path, false, key: key)))
            {
                db.EnableWriteAheadLogging();
                db.Execute("CREATE TABLE Latest (value INTEGER)");
                db.Execute("INSERT INTO Latest VALUES (99)");
                await Assert.That(SqlCipherMigrator.EnsureEncrypted(path, key)).IsFalse();
                var reopened = new SQLiteHelper(path, key);
                try
                {
                    var rows = await reopened.QueryAsync<WalValue>("SELECT value FROM Latest");
                    await Assert.That(rows.Single().value).IsEqualTo(99);
                }
                finally { await reopened.DisposeDbConnectionAsync(); }
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task EncryptedCustomAndOutboundProfilesReadThroughShareAndInnerFmt()
    {
        var dir = Directory.CreateTempSubdirectory("v2flux-share-enc-").FullName;
        try
        {
            var customPath = Path.Combine(dir, "custom.json");
            const string customJson = """{"outbounds":[{"protocol":"vless","settings":{"vnext":[{"address":"example.invalid","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001"}]}]}}]}""";
            V2FluxSecretFiles.WriteEncryptedText(customPath, customJson);
            var customProfile = new ProfileItem { IndexId = "c1", ConfigType = EConfigType.Custom, Address = customPath, Remarks = "EncNode" };
            var shareUri = ServiceLib.V2Flux.V2FluxShareHelper.TryBuildShareUri(customProfile);
            await Assert.That(shareUri).IsNotNull();
            await Assert.That(shareUri!.StartsWith("vless://", StringComparison.Ordinal)).IsTrue();

            var outboundPath = Path.Combine(dir, "outbound.json");
            const string outboundJson = """{"tag":"proxy","protocol":"freedom"}""";
            V2FluxSecretFiles.WriteEncryptedText(outboundPath, outboundJson);
            var outboundProfile = new ProfileItem { IndexId = "o1", ConfigType = EConfigType.Outbound, Address = outboundPath, Remarks = "EncOut" };
            var innerUri = ServiceLib.Handler.Fmt.InnerFmt.ToUri([outboundProfile]);
            await Assert.That(innerUri).IsNotNull();
            var resolved = ServiceLib.Handler.Fmt.InnerFmt.Resolve(innerUri!, "s1");
            await Assert.That(resolved).IsNotNull();
            await Assert.That(resolved!.Count).IsEqualTo(1);
            await Assert.That(resolved[0].Remarks).IsEqualTo("EncOut");
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class WalValue
    {
        public int value { get; set; }
    }

    [Test]
    public async Task MigrationRejectsCorruptProfilesAndNeverRewritesApplicationFiles()
    {
        var dir = Directory.CreateTempSubdirectory("v2flux-profile-").FullName;
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            string[] names = ["guiNConfig.json", "guiNDB.db", "guiNDB.db-wal", "v2flux.key", "Mixin.yaml", "broken.json"];
            foreach (var name in names) File.WriteAllText(Path.Combine(dir, name), name == "broken.json" ? "V2FXENC1bad" : "keep");
            await Assert.That(V2FluxSecretFiles.MigrateLegacyProfileFiles(names, dir, key)).IsEqualTo(0);
            foreach (var name in names)
                await Assert.That(File.ReadAllText(Path.Combine(dir, name))).IsEqualTo(name == "broken.json" ? "V2FXENC1bad" : "keep");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static MemoryStream CreatePackage(params (string Path, string Content)[] files)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry("package/" + path).Open());
                writer.Write(content);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
