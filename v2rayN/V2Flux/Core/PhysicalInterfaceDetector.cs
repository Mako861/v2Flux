using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace V2Flux.Core;

internal sealed record NetworkInterfaceCandidate(
    string Name,
    string Description,
    NetworkInterfaceType Type,
    OperationalStatus Status,
    bool HasIpv4Gateway,
    bool HasUsableIpv4,
    long Speed,
    int? Ipv4Index,
    uint? DefaultMetric = null);

public static class PhysicalInterfaceDetector
{
    private const uint PublicProbeIpv4NetworkOrder = 0x01010101u; // 1.1.1.1

    private static readonly string[] ExcludedTokens =
    [
        "wintun", "utun", "tun", "tap", "wireguard", "tailscale", "zerotier",
        "vethernet", "hyper-v", "vmware", "virtualbox", "vbox", "docker",
        "br-", "veth", "wsl", "nordlynx", "proton", "cloudflare", "warp",
        "radmin", "hamachi", "npcap",
        // macOS virtual / peer-to-peer / tunnel interfaces.
        "bridge", "vmnet", "awdl", "llw", "anpi", "feth", "gif", "stf", "ipsec"
    ];

    public static string? DetectDefaultInterface(string? tunDeviceName = null)
    {
        try
        {
            var candidates = WithRouteMetrics(ReadCandidates());
            var osBestIndex = TryGetWindowsBestInterfaceIndex();
            return SelectBestInterface(candidates, osBestIndex, tunDeviceName);
        }
        catch
        {
            return null;
        }
    }

    internal static string? SelectBestInterface(
        IEnumerable<NetworkInterfaceCandidate> candidates,
        int? osBestInterfaceIndex = null,
        string? tunDeviceName = null)
    {
        var physical = candidates
            .Where(c => IsEligiblePhysicalCandidate(c, tunDeviceName))
            .ToList();
        if (physical.Count == 0)
        {
            return null;
        }

        if (osBestInterfaceIndex is > 0 and var bestIndex)
        {
            var match = physical.FirstOrDefault(c => c.Ipv4Index == bestIndex);
            if (match is not null)
            {
                return match.Name;
            }
        }

        return physical
            .OrderBy(c => c.DefaultMetric ?? uint.MaxValue)
            .ThenBy(c => IsWiredEthernet(c.Type) ? 0 : c.Type == NetworkInterfaceType.Wireless80211 ? 1 : 2)
            .ThenByDescending(c => c.Speed)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .First()
            .Name;
    }

    private static bool IsEligiblePhysicalCandidate(NetworkInterfaceCandidate candidate, string? tunDeviceName)
    {
        if (candidate.Status != OperationalStatus.Up
            || candidate.Type is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel
            || !candidate.HasIpv4Gateway
            || !candidate.HasUsableIpv4
            || string.IsNullOrWhiteSpace(candidate.Name))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(tunDeviceName)
            && string.Equals(candidate.Name, tunDeviceName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !ContainsExcludedToken(candidate.Name) && !ContainsExcludedToken(candidate.Description);
    }

    private static bool ContainsExcludedToken(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var token in ExcludedTokens)
        {
            for (var start = 0; start < text.Length;)
            {
                var index = text.IndexOf(token, start, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                start = index + token.Length;
                // Numeric device suffixes (tun0) and generated bridge names are common.
                if ((index == 0 || !char.IsLetter(text[index - 1]))
                    && (start == text.Length || !char.IsLetter(text[start])
                        || token is "br-" or "veth" or "vbox" or "wintun"))
                    return true;
            }
        }
        return false;
    }

    private static bool IsWiredEthernet(NetworkInterfaceType type) =>
        type is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.Ethernet3Megabit;

    private static List<NetworkInterfaceCandidate> ReadCandidates()
    {
        var list = new List<NetworkInterfaceCandidate>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                var props = nic.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork
                    && !g.Address.Equals(System.Net.IPAddress.Any));
                if (!hasGateway)
                {
                    hasGateway = props.GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetworkV6
                        && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
                }
                var hasUsableAddress = props.UnicastAddresses.Any(u =>
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        return false;
                    }
                    var bytes = u.Address.GetAddressBytes();
                    return bytes[0] != 127 && !(bytes[0] == 169 && bytes[1] == 254);
                });
                if (!hasUsableAddress)
                {
                    hasUsableAddress = props.UnicastAddresses.Any(u =>
                        u.Address.AddressFamily == AddressFamily.InterNetworkV6
                        && !System.Net.IPAddress.IsLoopback(u.Address)
                        && !u.Address.IsIPv6LinkLocal
                        && !u.Address.IsIPv6Multicast);
                }
                int? index = null;
                try
                {
                    index = props.GetIPv4Properties()?.Index;
                }
                catch
                {
                    // Some platforms/adapters do not expose IPv4 interface index.
                }

                list.Add(new NetworkInterfaceCandidate(
                    nic.Name,
                    nic.Description,
                    nic.NetworkInterfaceType,
                    nic.OperationalStatus,
                    hasGateway,
                    hasUsableAddress,
                    nic.Speed,
                    index));
            }
            catch
            {
                // Ignore transient or unreadable network adapters.
            }
        }
        return list;
    }

    private static List<NetworkInterfaceCandidate> WithRouteMetrics(List<NetworkInterfaceCandidate> candidates)
    {
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var metrics = LinuxMetrics(File.ReadLines("/proc/net/route"));
                return candidates.Select(c => metrics.TryGetValue(c.Name, out var metric)
                    ? c with { DefaultMetric = metric } : c).ToList();
            }
            if (OperatingSystem.IsMacOS())
            {
                var defaultIf = TryGetMacOsDefaultInterface();
                if (!string.IsNullOrWhiteSpace(defaultIf))
                {
                    return candidates.Select(c => string.Equals(c.Name, defaultIf, StringComparison.OrdinalIgnoreCase)
                        ? c with { DefaultMetric = 0 } : c).ToList();
                }
            }
            if (OperatingSystem.IsWindows())
            {
                // IPv4 only. MIB_IPFORWARDROW.dwForwardMetric1 includes the interface cost.
                uint size = 0;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    var table = new uint[(size + 3) / 4];
                    var result = GetIpForwardTable(table, ref size, false);
                    if (result == 122 && size is > 0 and <= 16_777_216) continue;
                    if (result != 0) break;
                    var metrics = WindowsMetrics(table);
                    return candidates.Select(c => c.Ipv4Index is int index && metrics.TryGetValue(index, out var metric)
                        ? c with { DefaultMetric = metric } : c).ToList();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Keep the gateway and link heuristics when route information is unavailable.
        }
        return candidates;
    }

    internal static string? ParseMacOsDefaultRouteInterface(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("interface:", StringComparison.OrdinalIgnoreCase))
            {
                var name = line["interface:".Length..].Trim();
                return name.Length > 0 ? name : null;
            }
        }
        return null;
    }

    private static string? TryGetMacOsDefaultInterface()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "/sbin/route",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-n");
            psi.ArgumentList.Add("get");
            psi.ArgumentList.Add("default");
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null)
            {
                return null;
            }
            var outputTask = proc.StandardOutput.ReadToEndAsync();
            var errorTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(1500))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* Best-effort cleanup on timeout. */ }
                return null;
            }
            if (!Task.WaitAll([outputTask, errorTask], 500) || proc.ExitCode != 0)
            {
                return null;
            }
            return ParseMacOsDefaultRouteInterface(outputTask.Result);
        }
        catch
        {
            return null;
        }
    }

    internal static Dictionary<string, uint> LinuxMetrics(IEnumerable<string> lines)
    {
        Dictionary<string, uint> result = new(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 8 || fields[1] != "00000000" || fields[7] != "00000000"
                || !uint.TryParse(fields[3], System.Globalization.NumberStyles.HexNumber, null, out var flags)
                || (flags & 0x201) != 1 // UP, not REJECT
                || !uint.TryParse(fields[6], out var metric)) continue;
            result[fields[0]] = Math.Min(result.GetValueOrDefault(fields[0], uint.MaxValue), metric);
        }
        return result;
    }

    internal static Dictionary<int, uint> WindowsMetrics(ReadOnlySpan<uint> table)
    {
        // MIB_IPFORWARDTABLE starts with a count followed by 14-DWORD IPv4 rows.
        const int stride = 14;
        Dictionary<int, uint> result = new();
        if (table.IsEmpty || table[0] > (table.Length - 1) / stride) return result;
        for (int i = 0; i < table[0]; i++)
        {
            var row = table.Slice(1 + i * stride, stride);
            if (row[0] != 0 || row[1] != 0 || row[5] is not (3 or 4)) continue;
            int index = (int)row[4];
            result[index] = Math.Min(result.GetValueOrDefault(index, uint.MaxValue), row[9]);
        }
        return result;
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIpForwardTable([Out] uint[] table, ref uint size, bool order);

    private static int? TryGetWindowsBestInterfaceIndex()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            return GetBestInterface(PublicProbeIpv4NetworkOrder, out var bestIndex) == 0
                ? unchecked((int)bestIndex)
                : null;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetBestInterface(uint dwDestAddr, out uint pdwBestIfIndex);
}
