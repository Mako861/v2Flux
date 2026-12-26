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
    int? Ipv4Index);

public static class PhysicalInterfaceDetector
{
    private const uint PublicProbeIpv4NetworkOrder = 0x01010101u; // 1.1.1.1

    private static readonly string[] ExcludedTokens =
    [
        "wintun", "utun", "tun", "tap", "wireguard", "tailscale", "zerotier",
        "vethernet", "hyper-v", "vmware", "virtualbox", "vbox", "docker",
        "br-", "veth", "wsl", "nordlynx", "proton", "cloudflare", "warp",
        "radmin", "hamachi", "npcap"
    ];

    public static string? DetectDefaultInterface(string? tunDeviceName = null)
    {
        try
        {
            var candidates = ReadCandidates();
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
            .OrderBy(c => IsWiredEthernet(c.Type) ? 0 : c.Type == NetworkInterfaceType.Wireless80211 ? 1 : 2)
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
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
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
                var hasUsableIpv4 = props.UnicastAddresses.Any(u =>
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        return false;
                    }
                    var bytes = u.Address.GetAddressBytes();
                    return bytes[0] != 127 && !(bytes[0] == 169 && bytes[1] == 254);
                });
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
                    hasUsableIpv4,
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
