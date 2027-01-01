#nullable enable
using System.Security.Cryptography;
using System.Runtime.InteropServices;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// macOS Keychain protector (ThisDeviceOnly / non-iCloud-synced) bound to the application
/// identity via HKDF-SHA256 + AES-256-GCM.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsKeychainProtector : IMasterKeyProtector
{
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int ItemNotFound = -25300;
    private const int DuplicateItem = -25299;
    private static readonly byte[] AppAad = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.MacOsKeychain.v1");
    private static int _translocationWarningLogged;

    public KeyProtectionTier Tier => KeyProtectionTier.MacOsKeychainAppBound;

    public bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsMacOS())
            {
                return false;
            }
            WarnIfAppTranslocated();
            try
            {
                var key = TryReadOrCreateKek(createIfMissing: false);
                if (key is not null) CryptographicOperations.ZeroMemory(key);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public byte[] Protect(byte[] plaintextKey)
    {
        WarnIfAppTranslocated();
        var kek = TryReadOrCreateKek(createIfMissing: true)
            ?? throw new CryptographicException("macOS Keychain is unavailable for storing the v2Flux key.");
        using var wipeKek = new BufferWiper(kek);
        var derived = DeriveBoundKey(kek);
        using var wipeDerived = new BufferWiper(derived);
        return SecurityProtocol.AesGcmWrap(derived, plaintextKey, AppAad);
    }

    public byte[] Unprotect(byte[] wrappedKey)
    {
        WarnIfAppTranslocated();
        var kek = TryReadOrCreateKek(createIfMissing: false)
            ?? throw new CryptographicException("macOS Keychain entry for v2Flux key was not found.");
        using var wipeKek = new BufferWiper(kek);
        var derived = DeriveBoundKey(kek);
        using var wipeDerived = new BufferWiper(derived);
        return SecurityProtocol.AesGcmUnwrap(derived, wrappedKey, AppAad);
    }

    private static void WarnIfAppTranslocated()
    {
        if (SecurityProtocol.IsMacOsAppTranslocated()
            && Interlocked.CompareExchange(ref _translocationWarningLogged, 1, 0) == 0)
        {
            Logging.SaveLog("v2Flux is running under macOS App Translocation. Move v2Flux.app to /Applications before regular use.");
        }
    }

    private static byte[] DeriveBoundKey(byte[] kek)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, kek, 32, AppAad, "v2Flux.MacOsKeychain.AesGcm.v1"u8.ToArray());

    // Use the login keychain directly so new entries trust the signed application.
    // Preserve the service, account and Base64 format of entries created by older releases.
    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(IntPtr keychains,
        uint serviceLength, byte[] service, uint accountLength, byte[] account,
        out uint length, out IntPtr data, IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(IntPtr keychain,
        uint serviceLength, byte[] service, uint accountLength, byte[] account,
        uint length, byte[] data, IntPtr item);

    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(IntPtr attributes, IntPtr data);

    private static byte[]? TryReadOrCreateKek(bool createIfMissing)
    {
        var service = Encoding.UTF8.GetBytes(SecurityProtocol.MacKeychainService);
        var account = Encoding.UTF8.GetBytes(Environment.UserName);
        var status = SecKeychainFindGenericPassword(IntPtr.Zero, (uint)service.Length, service,
            (uint)account.Length, account, out var length, out var data, IntPtr.Zero);
        if (status == 0)
        {
            try
            {
                if (length != 44 || data == IntPtr.Zero)
                    throw new CryptographicException("Invalid Keychain key length.");
                return SecurityProtocol.DecodeStoreKey(Marshal.PtrToStringUTF8(data, (int)length)!);
            }
            finally
            {
                SecKeychainItemFreeContent(IntPtr.Zero, data);
            }
        }
        if (status != ItemNotFound)
            throw new CryptographicException($"Keychain lookup failed ({status}).");
        if (!createIfMissing) return null;

        var fresh = RandomNumberGenerator.GetBytes(32);
        var encoded = new byte[44];
        var stored = false;
        try
        {
            System.Buffers.Text.Base64.EncodeToUtf8(fresh, encoded, out _, out _);
            status = SecKeychainAddGenericPassword(IntPtr.Zero, (uint)service.Length, service,
                (uint)account.Length, account, (uint)encoded.Length, encoded, IntPtr.Zero);
            if (status == DuplicateItem) return TryReadOrCreateKek(createIfMissing: false);
            if (status != 0) throw new CryptographicException($"Keychain write failed ({status}).");
            stored = true;
            return fresh;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encoded);
            if (!stored) CryptographicOperations.ZeroMemory(fresh);
        }
    }
}

/// <summary>
/// Headless/locked-Keychain fallback on macOS: binds key derivation to IOPlatformUUID,
/// current UID, app identity, and an external per-user salt file stored outside guiConfigs/.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsMachineFallbackProtector : IMasterKeyProtector
{
    private static readonly byte[] AppAad = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.MacOsMachine.v1");

    public KeyProtectionTier Tier => KeyProtectionTier.MacOsMachineFallback;
    public bool IsAvailable => OperatingSystem.IsMacOS();

    public byte[] Protect(byte[] plaintextKey)
    {
        var key = DeriveKey(createSalt: true);
        using var wipeKey = new BufferWiper(key);
        return SecurityProtocol.AesGcmWrap(key, plaintextKey, AppAad);
    }

    public byte[] Unprotect(byte[] wrappedKey)
    {
        var key = DeriveKey(createSalt: false);
        using var wipeKey = new BufferWiper(key);
        return SecurityProtocol.AesGcmUnwrap(key, wrappedKey, AppAad);
    }

    private static byte[] DeriveKey(bool createSalt)
    {
        var salt = ExternalMachineSalt.LoadOrCreate(GetSaltPath(), createSalt);
        using var wipeSalt = new BufferWiper(salt);
        var platformUuid = ReadPlatformUuid(allowHostnameFallback: !createSalt);
        var ikm = Encoding.UTF8.GetBytes($"v2Flux.MacOs|{platformUuid}|{Environment.UserName}");
        using var wipeIkm = new BufferWiper(ikm);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, AppAad);
    }

    private static string GetSaltPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "Application Support", "v2Flux", "machine.salt");
    }

    private static string ReadPlatformUuid(bool allowHostnameFallback)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/sbin/ioreg",
                RedirectStandardOutput = true,
                RedirectStandardError = false,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-rd1");
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("IOPlatformExpertDevice");
            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                var output = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(2000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                }
                else
                {
                    foreach (var line in output.Split('\n'))
                    {
                        if (line.Contains("IOPlatformUUID", StringComparison.Ordinal))
                        {
                            var parts = line.Split('"');
                            if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
                            {
                                return parts[3];
                            }
                        }
                    }
                }
            }
        }
        catch when (allowHostnameFallback)
        {
            // Legacy unprotect compatibility fallback.
        }
        if (allowHostnameFallback)
        {
            return Environment.MachineName;
        }
        throw new CryptographicException("Unable to read macOS IOPlatformUUID for machine-bound key protection.");
    }
}
