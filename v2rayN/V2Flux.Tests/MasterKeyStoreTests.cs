using System.Security.Cryptography;
using ServiceLib.V2Flux.Security;

namespace V2Flux.Tests;

public class MasterKeyStoreTests
{
    private sealed class FakeProtector(KeyProtectionTier tier, bool available, byte xorMask) : IMasterKeyProtector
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
}
