using System.Security.Cryptography;
using System.Text.Json;
using SQLite;
using ServiceLib.Enums;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using ServiceLib.V2Flux.Runtime;
using ServiceLib.V2Flux.Security;
using V2Flux.Integration;
using V2Flux.KillSwitch;

namespace V2Flux.Tests;

public class Wave2SecurityAndRuntimeTests
{
    private sealed class RewrapProtector(KeyProtectionTier tier, bool needsRewrap) : IMasterKeyProtector
    {
        public KeyProtectionTier Tier => tier;
        public bool IsAvailable => true;
        public int ProtectCalls { get; private set; }
        public bool NeedsRewrap(byte[] wrappedKey) => needsRewrap;

        public byte[] Protect(byte[] plaintextKey)
        {
            ProtectCalls++;
            return [.. "V2FXSID2"u8, .. plaintextKey];
        }

        public byte[] Unprotect(byte[] wrappedKey)
            => wrappedKey.AsSpan().StartsWith("V2FXSID2"u8) ? wrappedKey[8..] : wrappedKey;
    }

    [Test]
    public async Task MasterKeyStoreRewrapsSameTierEnvelopeWhenNeedsRewrapReturnsTrue()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-sec4-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var keyPath = Path.Combine(dir, SecurityProtocol.KeyFileName);
            var originalKey = RandomNumberGenerator.GetBytes(32);
            var envelope = new KeyEnvelope(
                1,
                KeyProtectionTier.WindowsAppBoundService.ToString(),
                Convert.ToBase64String(originalKey),
                AppBindingHash: SecurityProtocol.ComputeAppBindingHash());
            await File.WriteAllTextAsync(keyPath, JsonSerializer.Serialize(envelope, SecurityJsonContext.Default.KeyEnvelope));

            var rewrapProtector = new RewrapProtector(KeyProtectionTier.WindowsAppBoundService, needsRewrap: true);
            var store = new MasterKeyStore(dir, [rewrapProtector]);
            var loaded = store.GetMasterKeyBytes();
            await Assert.That(loaded.SequenceEqual(originalKey)).IsTrue();
            await Assert.That(rewrapProtector.ProtectCalls).IsEqualTo(1);

            var noRewrapProtector = new RewrapProtector(KeyProtectionTier.WindowsAppBoundService, needsRewrap: false);
            var store2 = new MasterKeyStore(dir, [noRewrapProtector]);
            var loaded2 = store2.GetMasterKeyBytes();
            await Assert.That(loaded2.SequenceEqual(originalKey)).IsTrue();
            await Assert.That(noRewrapProtector.ProtectCalls).IsEqualTo(0);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task LinuxBrokerRejectsComPlusAndDotnetProfilingEnvVars()
    {
        if (!OperatingSystem.IsLinux())
        {
            Skip.When(true, "LinuxAppBoundBrokerServer is Linux-only.");
            return;
        }

        foreach (var varName in new[] { "COMPlus_StartupHooks", "COMPlus_EnableProfiling", "COMPlus_Profiler", "DOTNET_EnableProfiling", "DOTNET_Profiler" })
        {
            await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment($"{varName}=1\0")).IsTrue();
        }
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("HOME=/home/user\0PATH=/usr/bin\0")).IsFalse();
    }

    [Test]
    public async Task WindowsWfpBuildDhcpPermitsRespectsAllowDhcpIndependentlyOfAllowLan()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Method is pure managed logic returning structs without calling Win32 APIs.
        }
#pragma warning disable CA1416
        var dhcpOnly = WindowsWfpGuard.CountDhcpPermits(new EgressGuardOptions("v2flux_tun", "mihomo.exe", AllowLan: false, AllowDhcp: true));
        await Assert.That(dhcpOnly).IsEqualTo(4);

        var dhcpOff = WindowsWfpGuard.CountDhcpPermits(new EgressGuardOptions("v2flux_tun", "mihomo.exe", AllowLan: true, AllowDhcp: false));
        await Assert.That(dhcpOff).IsEqualTo(0);
#pragma warning restore CA1416
    }

    [Test]
    public async Task SqlCipherMigratorExportsPlaintextDatabaseUsingSingleQuotedKey()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-sec9-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var dbPath = Path.Combine(dir, "legacy.db");
            using (var conn = new SQLiteConnection(new SQLiteConnectionString(dbPath, storeDateTimeAsTicks: false)))
            {
                conn.Execute("CREATE TABLE Sample (Id INTEGER PRIMARY KEY, Name TEXT);");
                conn.Execute("INSERT INTO Sample (Id, Name) VALUES (1, 'ok');");
            }

            var keyHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            var sqlCipherKey = $"x'{keyHex}'";
            var migrated = SqlCipherMigrator.EnsureEncrypted(dbPath, sqlCipherKey);
            await Assert.That(migrated).IsTrue();
            await Assert.That(SqlCipherMigrator.IsPlaintextSqliteFile(dbPath)).IsFalse();

            using var verify = new SQLiteConnection(new SQLiteConnectionString(dbPath, storeDateTimeAsTicks: false, key: sqlCipherKey));
            var value = verify.ExecuteScalar<string>("SELECT Name FROM Sample WHERE Id = 1;");
            await Assert.That(value).IsEqualTo("ok");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task CoreConfigValidatorSemanticKeyFallsBackToEmptyOnInvalidPath()
    {
        var key = CoreConfigValidator.TryBuildSemanticValidationKey(ECoreType.Xray, "sem-1", "/nonexistent\0invalid/xray");
        await Assert.That(key).IsEqualTo(string.Empty);
    }

    [Test]
    public async Task StageArchivePreservesSourceArchiveInsideTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-run12-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var sourcePath = Path.Combine(dir, $"{LocalGuiArchiveUpdate.LocalArchivePrefix}existing.zip");
            await File.WriteAllBytesAsync(sourcePath, [1, 2, 3, 4]);

            var staged = await LocalGuiArchiveUpdate.StageArchiveAsync(sourcePath, dir);
            await Assert.That(File.Exists(sourcePath)).IsTrue();
            await Assert.That(File.Exists(staged)).IsTrue();
            await Assert.That(staged).IsNotEqualTo(sourcePath);
            await Assert.That((await File.ReadAllBytesAsync(staged)).SequenceEqual(new byte[] { 1, 2, 3, 4 })).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ReloadCoordinatorClearsStaleFailureOnCoalescedSuccessAndCallsSetBusyFalseOnce()
    {
        var coordinator = new ReloadCoordinator();
        var attempts = 0;
        Task? secondRequest = null;

        await coordinator.RunAsync(startup: false, async _ =>
        {
            attempts++;
            if (attempts == 1)
            {
                secondRequest = coordinator.RunAsync(startup: false, _ => Task.CompletedTask, _ => { });
                throw new InvalidOperationException("first failed");
            }
            await Task.CompletedTask;
        }, _ => { });
        if (secondRequest is not null) await secondRequest;
        await Assert.That(attempts).IsEqualTo(2);

        var busyFalseCalls = 0;
        var threw = false;
        try
        {
            await coordinator.RunAsync(startup: false, _ => Task.CompletedTask, busy =>
            {
                if (!busy)
                {
                    busyFalseCalls++;
                    throw new InvalidOperationException("setBusy(false) boom");
                }
            });
        }
        catch (InvalidOperationException ex) when (ex.Message == "setBusy(false) boom")
        {
            threw = true;
        }
        await Assert.That(threw).IsTrue();
        await Assert.That(busyFalseCalls).IsEqualTo(1);
    }

    [Test]
    public async Task ConfigViewServiceTryReadDiskSnapshotHandlesMissingFileWithoutThrowing()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"v2fl-missing-{Guid.NewGuid():N}.json");
        var ok = ConfigViewService.TryReadDiskSnapshot(missing, out var content, out _);
        await Assert.That(ok).IsFalse();
        await Assert.That(content).IsEqualTo(string.Empty);
    }
}
