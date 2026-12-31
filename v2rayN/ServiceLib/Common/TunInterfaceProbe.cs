using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ServiceLib.Common;

/// <summary>
/// Cross-platform check that the Mihomo TUN/Wintun adapter exists.
/// Process liveness alone does not prove that the tunnel was created, but the
/// adapter's OperationalStatus is not reliable on Windows: Wintun may report
/// Down/Unknown while the tunnel is fully usable. Readiness and loss detection
/// therefore rely on adapter presence (name/description) with an OS fallback,
/// not on OperationalStatus alone. (This is the 8.0.5.10 regression fix: a
/// strict Status == Up check rejected healthy Windows TUN adapters.)
/// </summary>
public static class TunInterfaceProbe
{
    // NetworkInterface.GetAllNetworkInterfaces() allocates a fresh snapshot and
    // is called by the health timer and the TUN watchdog. A short-lived cache
    // keeps periodic checks cheap without hiding a real adapter change for long.
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan FallbackCacheLifetime = TimeSpan.FromMilliseconds(700);
    private static readonly object CacheLock = new();
    private static string? _cachedDevice;
    private static DateTime _cachedAtUtc = DateTime.MinValue;
    private static bool _cachedValue;

    private static readonly object FallbackLock = new();
    private static string? _fallbackDevice;
    private static DateTime _fallbackAtUtc = DateTime.MinValue;
    private static bool _fallbackValue;
    private static string? _activeTunDeviceName;

    public static string GetActiveTunDeviceName()
        => Volatile.Read(ref _activeTunDeviceName) ?? ServiceLib.V2Flux.V2FluxConstants.TunDeviceName;

    public static void SetActiveTunDeviceName(string? deviceName)
    {
        var normalized = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
        Volatile.Write(ref _activeTunDeviceName, normalized);
    }

    public static void ResetActiveTunDeviceName()
        => Volatile.Write(ref _activeTunDeviceName, null);

    public static HashSet<string> SnapshotUtunInterfaces()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (IsUtunName(nic.Name))
                {
                    result.Add(nic.Name);
                }
            }
        }
        catch
        {
            // Return an empty snapshot on restricted systems.
        }
        return result;
    }

    public static bool TryDetectMacOsTunInterface(IReadOnlySet<string>? existingUtuns, out string? detectedDevice)
    {
        detectedDevice = null;
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.NetworkInterfaceType != NetworkInterfaceType.Loopback && IsUtunName(nic.Name))
                .Select(nic => (nic.Name, (IReadOnlyList<IPAddress>)nic.GetIPProperties().UnicastAddresses.Select(a => a.Address).ToArray()))
                .ToArray();
            detectedDevice = SelectMacOsTunInterface(candidates, existingUtuns);
            return detectedDevice is not null;
        }
        catch
        {
            return false;
        }
    }

    internal static string? SelectMacOsTunInterface(
        IEnumerable<(string Name, IReadOnlyList<IPAddress> Addresses)> candidates,
        IReadOnlySet<string>? existingUtuns)
    {
        string? newAnyUsable = null;
        string? reusedMihomoRange = null;
        foreach (var (name, addresses) in candidates)
        {
            if (!IsUtunName(name) || !HasUsableIp(addresses))
            {
                continue;
            }
            var isNew = existingUtuns is null || !existingUtuns.Contains(name);
            var hasMihomoRange = HasMihomoTunIpv4(addresses);
            if (isNew && hasMihomoRange)
            {
                return name;
            }
            if (isNew && newAnyUsable is null)
            {
                newAnyUsable = name;
            }
            else if (!isNew && hasMihomoRange && reusedMihomoRange is null)
            {
                reusedMihomoRange = name;
            }
        }
        return newAnyUsable ?? reusedMihomoRange;
    }

    public static bool IsUtunName(string? name)
    {
        if (string.IsNullOrEmpty(name) || !name.StartsWith("utun", StringComparison.OrdinalIgnoreCase) || name.Length <= 4)
        {
            return false;
        }
        for (var i = 4; i < name.Length; i++)
        {
            if (!char.IsAsciiDigit(name[i]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool HasMihomoTunIpv4(IEnumerable<IPAddress> addresses)
    {
        foreach (var address in addresses)
        {
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = address.GetAddressBytes();
                // Mihomo / sing-tun default fake-ip / TUN subnet: 198.18.0.0/15.
                if (bytes[0] == 198 && (bytes[1] & 0xFE) == 18)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool IsUp(string? deviceName, bool fresh = false)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        if (!fresh)
        {
            lock (CacheLock)
            {
                if (string.Equals(_cachedDevice, deviceName, StringComparison.OrdinalIgnoreCase)
                    && DateTime.UtcNow - _cachedAtUtc < CacheLifetime)
                {
                    return _cachedValue;
                }
            }
        }

        // Readiness/watchdog checks bypass the short cache so a just-created
        // or just-vanished adapter is seen immediately. The OS fallback is
        // throttled separately: it is only used when the managed API misses
        // the adapter, and running ipconfig on every 100 ms poll would be too
        // expensive during startup.
        var value = ProbeNetworkInterfaces(deviceName) || ProbeOsFallback(deviceName);
        lock (CacheLock)
        {
            _cachedDevice = deviceName;
            _cachedAtUtc = DateTime.UtcNow;
            _cachedValue = value;
        }
        return value;
    }

    /// <summary>
    /// Readiness check used during startup: waits until the adapter exists in
    /// the OS network stack AND has a usable unicast IP assigned (not APIPA or
    /// link-local). Avoids reporting "TUN ready" before Windows finishes
    /// assigning the tunnel address (e.g. 198.18.0.1).
    /// </summary>
    public static bool IsReady(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return false;
        }

        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(nic =>
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && MatchesAdapter(nic.Name, nic.Description, deviceName)
                && HasUsableIp(nic.GetIPProperties().UnicastAddresses.Select(a => a.Address)));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Fast in-memory check (no ipconfig/netsh spawn) used before deciding
    /// whether pnputil /remove-device needs to run.
    /// </summary>
    internal static bool IsAdapterPresentInManagedApi(string deviceName)
        => !string.IsNullOrWhiteSpace(deviceName) && ProbeNetworkInterfaces(deviceName);

    /// <summary>
    /// Checks multiple adapter names using a single NetworkInterface snapshot.
    /// </summary>
    internal static string[] GetPresentAdaptersInManagedApi(IEnumerable<string> deviceNames)
    {
        var candidates = deviceNames.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        if (candidates.Length == 0)
        {
            return [];
        }
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .ToArray();
            return candidates
                .Where(name => nics.Any(nic => MatchesAdapter(nic.Name, nic.Description, name)))
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    internal static bool HasUsableIp(IEnumerable<IPAddress> addresses)
    {
        foreach (var address in addresses)
        {
            if (IPAddress.IsLoopback(address))
            {
                continue;
            }
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                if (address.Equals(IPAddress.Any))
                {
                    continue;
                }
                var bytes = address.GetAddressBytes();
                if (bytes[0] == 169 && bytes[1] == 254)
                {
                    continue;
                }
                return true;
            }
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (!address.Equals(IPAddress.IPv6Any) && !address.IsIPv6LinkLocal)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Pure name/description match used by <see cref="ProbeNetworkInterfaces" />.
    /// Presence is intentional: Wintun's OperationalStatus may be Down/Unknown
    /// even when the TUN adapter is working.
    /// </summary>
    internal static bool MatchesAdapter(string? name, string? description, string deviceName)
    {
        if (IsUtunName(deviceName))
        {
            return string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase);
        }
        return (name?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) ?? false)
            || (description?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static bool ProbeNetworkInterfaces(string deviceName)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(nic =>
                nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                && MatchesAdapter(nic.Name, nic.Description, deviceName));
        }
        catch
        {
            // The managed API can fail on restricted systems; the OS fallback
            // below still gets a chance to confirm the adapter.
            return false;
        }
    }

    private static bool ProbeOsFallback(string deviceName)
    {
        lock (FallbackLock)
        {
            if (string.Equals(_fallbackDevice, deviceName, StringComparison.OrdinalIgnoreCase)
                && DateTime.UtcNow - _fallbackAtUtc < FallbackCacheLifetime)
            {
                return _fallbackValue;
            }

            var value = ProbeOs(deviceName);
            _fallbackDevice = deviceName;
            _fallbackAtUtc = DateTime.UtcNow;
            _fallbackValue = value;
            return value;
        }
    }

    private static bool ProbeOs(string deviceName)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                // TUN devices are represented as /sys/class/net/<name>.
                return Directory.Exists($"/sys/class/net/{deviceName}");
            }
            if (OperatingSystem.IsWindows())
            {
                // ipconfig /all lists every adapter, including a Wintun device
                // that NetworkInterface may omit or report with an odd status.
                // Our device name is ASCII, so OEM console encoding is not an
                // issue for this substring check.
                var output = RunCommand("ipconfig.exe", "/all", 1800);
                if (output?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) == true)
                {
                    return true;
                }
                // netsh also lists disconnected/not-yet-bound adapters and uses
                // the interface alias (our device name) directly.
                var netsh = RunCommand("netsh.exe", "interface show interface", 1200);
                return netsh?.Contains(deviceName, StringComparison.OrdinalIgnoreCase) == true;
            }
            if (OperatingSystem.IsMacOS())
            {
                var output = RunCommand("ifconfig", deviceName, 1200);
                return output?.Contains("flags=", StringComparison.OrdinalIgnoreCase) == true;
            }
        }
        catch
        {
            // Probe is advisory at this level; never crash a health check.
        }
        return false;
    }

    private static string? RunCommand(string fileName, string arguments, int timeoutMs)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            process.Start();
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            // WaitForExit(timeout) does not wait for redirected output to drain.
            // Bound the wait so a stuck child cannot block a health check.
            if (!Task.WaitAll([outputTask, errorTask], 500))
            {
                return null;
            }
            return outputTask.Result;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Short diagnostic snapshot for timeout logs: matching or tunnel-like
    /// adapters with their names/descriptions/status. Never contains secrets.
    /// </summary>
    public static string GetDiagnostics(string? deviceName)
    {
        try
        {
            var nics = NetworkInterface.GetAllNetworkInterfaces();
            var matching = nics
                .Where(nic => (deviceName is not null && MatchesAdapter(nic.Name, nic.Description, deviceName))
                              || (nic.Name?.Contains("tun", StringComparison.OrdinalIgnoreCase) ?? false)
                              || (nic.Description?.Contains("wintun", StringComparison.OrdinalIgnoreCase) ?? false)
                              || (nic.Description?.Contains("tun", StringComparison.OrdinalIgnoreCase) ?? false))
                .Select(nic => $"{nic.Name}|{nic.Description}|{nic.OperationalStatus}")
                .ToArray();
            var summary = matching.Length == 0 ? "no matching adapters" : string.Join("; ", matching);
            return $"adapters total={nics.Length}; matching: {summary}";
        }
        catch (Exception ex)
        {
            return $"probe diagnostics failed: {ex.GetType().Name}";
        }
    }
}
