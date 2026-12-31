using System.Security.Cryptography;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

public class MasterKeyStoreTests
{
    internal sealed class FakeProtector(KeyProtectionTier tier, bool available, byte xorMask) : IMasterKeyProtector
    {
        public KeyProtectionTier Tier => tier;
        public bool IsAvailable { get; set; } = available;
        public int ProtectCalls { get; private set; }
        public int UnprotectCalls { get; private set; }

        public byte[] Protect(byte[] plaintextKey)
        {
            ProtectCalls++;
            return plaintextKey.Select(b => (byte)(b ^ xorMask)).ToArray();
        }

        public byte[] Unprotect(byte[] wrappedKey)
        {
            UnprotectCalls++;
            return wrappedKey.Select(b => (byte)(b ^ xorMask)).ToArray();
        }
    }

    [Test]
    public async Task StoreKeyDecodeDistinguishesCorruptionFromMissingKey()
    {
        byte[] key = RandomNumberGenerator.GetBytes(32);
        var text = Convert.ToBase64String(key) + "\n";
        await Assert.That(SecurityProtocol.DecodeStoreKey(text).SequenceEqual(key)).IsTrue();
        foreach (var bad in new[] { "", "bad!", "YQ==", Convert.ToBase64String(new byte[33]) })
            await Assert.That(() => SecurityProtocol.DecodeStoreKey(bad)).Throws<CryptographicException>();
    }

    [Test]
    public async Task BrokerSeparatesClientIdentitiesAndPreservesLegacyBinding()
    {
        const string path = "test-app";
        var legacy = SHA256.HashData("v2Flux.WinBroker.v1|test-app"u8);
        await Assert.That(legacy.SequenceEqual(SecurityProtocol.WindowsBrokerEntropy(path, null))).IsTrue();
        var bound = SecurityProtocol.WindowsBrokerEntropy(path, "S-1-5-21-1");
        await Assert.That(bound.SequenceEqual(legacy)).IsFalse();
        await Assert.That(bound.SequenceEqual(SecurityProtocol.WindowsBrokerEntropy(path, "S-1-5-21-2"))).IsFalse();
        await Assert.That(bound.SequenceEqual(SecurityProtocol.WindowsBrokerEntropy("other", "S-1-5-21-1"))).IsFalse();
    }

    [Test]
    public async Task WindowsBrokerRoundTripsAndReadsLegacyDpapi()
    {
        if (!OperatingSystem.IsWindows())
            { Skip.When(true, "Requires Windows DPAPI."); return; }
        const string path = "test-app";
        const string sid = "S-1-5-21-1";
        byte[] data = [1, 2, 3];
        var old = ProtectedData.Protect(data, SHA256.HashData("v2Flux.WinBroker.v1|test-app"u8), DataProtectionScope.CurrentUser);
        await Assert.That(WindowsAppBoundBrokerServer.Transform("unprotect", old, path, sid).SequenceEqual(data)).IsTrue();
        var current = WindowsAppBoundBrokerServer.Transform("protect-v2", data, path, sid);
        await Assert.That(WindowsAppBoundBrokerServer.Transform("unprotect", current, path, sid).SequenceEqual(data)).IsTrue();
        await Assert.That(() => OperatingSystem.IsWindows()
            ? WindowsAppBoundBrokerServer.Transform("unprotect", current, path, "S-1-5-21-2") : data).Throws<CryptographicException>();
    }

    [Test]
    public async Task WipesOwnedBufferEvenOnFailure()
    {
        byte[] buffer = [1, 2, 3];
        try
        {
            using var wipe = new BufferWiper(buffer);
            throw new IOException();
        }
        catch (IOException) { }
        await Assert.That(buffer.All(b => b == 0)).IsTrue();
    }

    [Test]
    public async Task LinuxRequiresStableIdForNewKeys()
    {
        if (!OperatingSystem.IsLinux()) return;
        static string Missing(string path) => throw new FileNotFoundException();
        await Assert.That(() => OperatingSystem.IsLinux() ? LinuxMachineFallbackProtector.ReadMachineId(false, Missing) : "").Throws<CryptographicException>();
        await Assert.That(() => OperatingSystem.IsLinux() ? LinuxMachineFallbackProtector.ReadMachineId(false, _ => new string('0', 32)) : "").Throws<CryptographicException>();
        await Assert.That(LinuxMachineFallbackProtector.ReadMachineId(true, Missing)).IsEqualTo(Environment.MachineName);
        var id = new string('a', 32);
        await Assert.That(LinuxMachineFallbackProtector.ReadMachineId(false, path => path.StartsWith("/etc/") ? "uninitialized" : id)).IsEqualTo(id);
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2flux-key-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Test]
    public async Task CreatesPersistsAndReloadsMasterKeyWithDomainSeparation()
    {
        var dir = CreateTempDir();
        try
        {
            var protector = new FakeProtector(KeyProtectionTier.LinuxMachineFallback, available: true, xorMask: 0x5A);
            var store1 = new MasterKeyStore(dir, [protector]);
            var master1 = store1.GetMasterKeyBytes();
            var fileKey1 = store1.GetFileEncryptionKey();

            await Assert.That(master1.Length).IsEqualTo(32);
            await Assert.That(fileKey1.Length).IsEqualTo(32);
            await Assert.That(master1.SequenceEqual(fileKey1)).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dir, "v2flux.key"))).IsTrue();

            var store2 = new MasterKeyStore(dir, [protector]);
            var master2 = store2.GetMasterKeyBytes();
            var fileKey2 = store2.GetFileEncryptionKey();

            await Assert.That(master2.SequenceEqual(master1)).IsTrue();
            await Assert.That(fileKey2.SequenceEqual(fileKey1)).IsTrue();
            await Assert.That(protector.ProtectCalls).IsEqualTo(1);
            await Assert.That(protector.UnprotectCalls).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task UpgradesEnvelopeWhenHigherTierBrokerBecomesAvailable()
    {
        var dir = CreateTempDir();
        try
        {
            var broker = new FakeProtector(KeyProtectionTier.LinuxAppBoundBroker, available: false, xorMask: 0x33);
            var fallback = new FakeProtector(KeyProtectionTier.LinuxMachineFallback, available: true, xorMask: 0x77);

            var store1 = new MasterKeyStore(dir, [broker, fallback]);
            var master1 = store1.GetMasterKeyBytes();
            await Assert.That(store1.ActiveTier).IsEqualTo(KeyProtectionTier.LinuxMachineFallback);

            broker.IsAvailable = true;
            var store2 = new MasterKeyStore(dir, [broker, fallback]);
            var master2 = store2.GetMasterKeyBytes();

            await Assert.That(master2.SequenceEqual(master1)).IsTrue();
            await Assert.That(store2.ActiveTier).IsEqualTo(KeyProtectionTier.LinuxAppBoundBroker);
            await Assert.That(broker.ProtectCalls).IsEqualTo(1);
            await Assert.That(fallback.UnprotectCalls).IsEqualTo(1);

            var store3 = new MasterKeyStore(dir, [broker, fallback]);
            var master3 = store3.GetMasterKeyBytes();
            await Assert.That(master3.SequenceEqual(master1)).IsTrue();
            await Assert.That(broker.UnprotectCalls).IsEqualTo(1);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task RejectsWrongBindingBeforeUnwrap()
    {
        var dir = CreateTempDir();
        try
        {
            var protector = new FakeProtector(KeyProtectionTier.LinuxMachineFallback, true, 0x11);
            _ = new MasterKeyStore(dir, [protector]).GetMasterKeyBytes();
            var file = Path.Combine(dir, "v2flux.key");
            File.WriteAllText(file, File.ReadAllText(file).Replace(SecurityProtocol.ComputeAppBindingHash(), "wrong"));
            await Assert.That(() => new MasterKeyStore(dir, [protector]).GetMasterKeyBytes()).Throws<CryptographicException>();
            await Assert.That(protector.UnprotectCalls).IsEqualTo(0);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task TamperedEnvelopeFailsToUnprotect()
    {
        var dir = CreateTempDir();
        try
        {
            var store1 = new MasterKeyStore(dir, [new FakeProtector(KeyProtectionTier.LinuxMachineFallback, true, 0x11)]);
            _ = store1.GetMasterKeyBytes();

            var keyFile = Path.Combine(dir, "v2flux.key");
            var tampered = File.ReadAllText(keyFile).Replace("\"Version\": 1", "\"Version\": 99");
            File.WriteAllText(keyFile, tampered);

            var store2 = new MasterKeyStore(dir, [new FakeProtector(KeyProtectionTier.LinuxMachineFallback, true, 0x11)]);
            await Assert.That(() => store2.GetMasterKeyBytes()).Throws<CryptographicException>();
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public async Task PlatformDefaultStoreProducesValidSqlCipherHexKey()
    {
        var hex = MasterKeyStore.Default.GetSqlCipherKeyHex();
        await Assert.That(hex.StartsWith("x'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(hex.EndsWith("'", StringComparison.Ordinal)).IsTrue();
        await Assert.That(hex.Length).IsEqualTo(67); // x' + 64 hex chars + '
    }

    [Test]
    public async Task LinuxBrokerRejectsUnsafeCallerEnvironment()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("PATH=/usr/bin\0HOME=/home/user\0")).IsFalse();
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("LD_PRELOAD=\0PATH=/usr/bin\0")).IsFalse();
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("LD_PRELOAD=/tmp/inject.so\0")).IsTrue();
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("DOTNET_STARTUP_HOOKS=/tmp/hook.dll\0")).IsTrue();
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("CORECLR_PROFILER={00000000-0000-0000-0000-000000000000}\0")).IsTrue();
        await Assert.That(LinuxAppBoundBrokerServer.HasUnsafeProcessEnvironment("LD_LIBRARY_PATH=/tmp/lib\0")).IsTrue();
    }
}
