namespace ServiceLib.Tests.Common;

/// <summary>
/// TUN readiness must be based on adapter presence, not OperationalStatus:
/// Wintun on Windows can report Down/Unknown while the tunnel is usable.
/// </summary>
public class TunInterfaceProbeTests
{
    [Test]
    public async Task UtunRequiresExactInterfaceName()
    {
        await Assert.That(TunInterfaceProbe.MatchesAdapter("utun10", "utun1", "utun1")).IsFalse();
        await Assert.That(TunInterfaceProbe.MatchesAdapter("UTUN1", null, "utun1")).IsTrue();
    }

    [Test]
    [Arguments("v2flux_tun", "Wintun Userspace Tunnel")]
    [Arguments("v2flux_tun 2", null)]
    [Arguments(null, "Wintun Userspace Tunnel (v2flux_tun)")]
    public async Task MatchesAdapter_PresenceByAliasOrDescription(string? name, string? description)
    {
        await Assert.That(TunInterfaceProbe.MatchesAdapter(name, description, "v2flux_tun")).IsTrue();
    }

    [Test]
    [Arguments("Ethernet", "Intel(R) Ethernet Connection")]
    [Arguments("WLAN", "Wireless")]
    [Arguments("", "")]
    [Arguments(null, null)]
    public async Task MatchesAdapter_ForeignAdapters_AreRejected(string? name, string? description)
    {
        await Assert.That(TunInterfaceProbe.MatchesAdapter(name, description, "v2flux_tun")).IsFalse();
    }

    [Test]
    public async Task HasUsableIp_AcceptsTunnelAddressesAndRejectsLinkLocalLoopbackOrApipa()
    {
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Parse("198.18.0.1")])).IsTrue();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Parse("fd00::1")])).IsTrue();
        await Assert.That(TunInterfaceProbe.HasUsableIp([])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Loopback])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.IPv6Loopback])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Any])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.IPv6Any])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Parse("169.254.1.2")])).IsFalse();
        await Assert.That(TunInterfaceProbe.HasUsableIp([IPAddress.Parse("fe80::1")])).IsFalse();
    }
}
