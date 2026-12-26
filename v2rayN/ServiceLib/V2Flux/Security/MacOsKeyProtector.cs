using System.Security.Cryptography;

namespace ServiceLib.V2Flux.Security;

/// <summary>
/// macOS Keychain protector (ThisDeviceOnly / non-iCloud-synced) bound to the application
/// identity via HKDF-SHA256 + AES-256-GCM.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class MacOsKeychainProtector : IMasterKeyProtector
{
    private static readonly byte[] AppAad = SecurityProtocol.ComputeAppBindingEntropy("v2Flux.MacOsKeychain.v1");

    public KeyProtectionTier Tier => KeyProtectionTier.MacOsKeychainAppBound;

    public bool IsAvailable
    {
        get
        {
            if (!OperatingSystem.IsMacOS() || !File.Exists("/usr/bin/security"))
            {
                return false;
            }
            try
            {
                return TryReadOrCreateKek(createIfMissing: false) is not null || CanProbeKeychain();
            }
            catch
            {
                return false;
            }
        }
    }

    public byte[] Protect(byte[] plaintextKey)
    {
        var kek = TryReadOrCreateKek(createIfMissing: true)
            ?? throw new CryptographicException("macOS Keychain is unavailable for storing the v2Flux key.");
        var derived = DeriveBoundKey(kek);
        return SecurityProtocol.AesGcmWrap(derived, plaintextKey, AppAad);
    }

    public byte[] Unprotect(byte[] wrappedKey)
    {
        var kek = TryReadOrCreateKek(createIfMissing: false)
            ?? throw new CryptographicException("macOS Keychain entry for v2Flux key was not found.");
        var derived = DeriveBoundKey(kek);
        return SecurityProtocol.AesGcmUnwrap(derived, wrappedKey, AppAad);
    }

    private static byte[] DeriveBoundKey(byte[] kek)
        => HKDF.DeriveKey(HashAlgorithmName.SHA256, kek, 32, AppAad, "v2Flux.MacOsKeychain.AesGcm.v1"u8.ToArray());

    private static bool CanProbeKeychain()
    {
        var (exitCode, _, _) = RunSecurity(["list-keychains"], timeoutMs: 2000);
        return exitCode == 0;
    }

    private static byte[]? TryReadOrCreateKek(bool createIfMissing)
    {
        var account = Environment.UserName;
        var (readExit, readOut, _) = RunSecurity(
            ["find-generic-password", "-s", SecurityProtocol.MacKeychainService, "-a", account, "-w"],
            timeoutMs: 3000);
        if (readExit == 0)
        {
            var trimmed = readOut.Trim();
            if (trimmed.Length > 0)
            {
                try
                {
                    var existing = Convert.FromBase64String(trimmed);
                    if (existing.Length == 32)
                    {
                        return existing;
                    }
                }
                catch
                {
                    // Treat corrupt value as missing.
                }
            }
        }

        if (!createIfMissing)
        {
            return null;
        }

        var fresh = RandomNumberGenerator.GetBytes(32);
        var encoded = Convert.ToBase64String(fresh);
        // -U updates if present; -s/-a scope to service/account on the login keychain (device-local).
        var (writeExit, _, _) = RunSecurity(
            ["add-generic-password", "-U", "-s", SecurityProtocol.MacKeychainService, "-a", account, "-w", encoded],
            timeoutMs: 3000);
        return writeExit == 0 ? fresh : null;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunSecurity(string[] args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/bin/security",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return (-1, string.Empty, string.Empty);
            }
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return (-1, string.Empty, string.Empty);
            }
            return (proc.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
        catch
        {
            return (-1, string.Empty, string.Empty);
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
        => SecurityProtocol.AesGcmWrap(DeriveKey(createSalt: true), plaintextKey, AppAad);

    public byte[] Unprotect(byte[] wrappedKey)
        => SecurityProtocol.AesGcmUnwrap(DeriveKey(createSalt: false), wrappedKey, AppAad);

    private static byte[] DeriveKey(bool createSalt)
    {
        var salt = ExternalMachineSalt.LoadOrCreate(GetSaltPath(), createSalt);
        var platformUuid = ReadPlatformUuid();
        var ikm = Encoding.UTF8.GetBytes($"v2Flux.MacOs|{platformUuid}|{Environment.UserName}");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, AppAad);
    }

    private static string GetSaltPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "Application Support", "v2Flux", "machine.salt");
    }

    private static string ReadPlatformUuid()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "/usr/sbin/ioreg",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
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
                proc.WaitForExit(2000);
                foreach (var line in output.Split('\n'))
                {
                    if (line.Contains("IOPlatformUUID", StringComparison.Ordinal))
                    {
                        var parts = line.Split('"');
                        if (parts.Length >= 4)
                        {
                            return parts[3];
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall through to hostname.
        }
        return Environment.MachineName;
    }
}
