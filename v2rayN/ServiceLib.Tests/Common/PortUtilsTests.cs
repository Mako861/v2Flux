namespace ServiceLib.Tests.Common;

/// <summary>
/// Port helpers must detect occupied loopback ports (TCP and UDP), report
/// release, and never hand out an occupied port from GetFreePort.
/// Every test binds its own loopback port, so no fixed "foreign" ports are
/// touched; the class is serialized to avoid cross-test port reuse races.
/// </summary>
[NotInParallel]
public class PortUtilsTests
{
    [Test]
    public async Task IsPortInUse_InvalidAndZeroPorts_AreFalse()
    {
        await PortUtils.IsPortInUse(0).Should().BeFalse();
        await PortUtils.IsPortInUse(-1).Should().BeFalse();
        await PortUtils.IsPortInUse(65536).Should().BeFalse();
        await Utils.IsPortInUse(0).Should().BeFalse();
    }

    [Test]
    public async Task IsPortInUse_TcpListener_DetectedAndReleased()
    {
        var (listener, port) = BindFreeNonEphemeralTcpListener();
        try
        {
            await PortUtils.IsPortInUse(port).Should().BeTrue();
            await Utils.IsPortInUse(port).Should().BeTrue();
        }
        finally
        {
            listener.Stop();
        }

        await (await IsPortFreeAsync(port, TimeSpan.FromSeconds(3))).Should().BeTrue();
        await PortUtils.IsPortInUse(port).Should().BeFalse();
    }

    [Test]
    public async Task IsPortInUse_UdpClient_DetectedAndReleased()
    {
        var (udp, port) = BindFreeNonEphemeralUdpClient();
        try
        {
            await PortUtils.IsPortInUse(port).Should().BeTrue();
        }
        finally
        {
            udp.Dispose();
        }

        await (await IsPortFreeAsync(port, TimeSpan.FromSeconds(3))).Should().BeTrue();
        await PortUtils.IsPortInUse(port).Should().BeFalse();
    }

    [Test]
    public async Task WaitForPortFreeAsync_ReturnsFalseWhilePortStaysBusy()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var free = await PortUtils.WaitForPortFreeAsync(port, TimeSpan.FromMilliseconds(350));
            await free.Should().BeFalse();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Test]
    public async Task WaitForPortFreeAsync_ReturnsTrueAsSoonAsPortIsReleased()
    {
        var (listener, port) = BindFreeNonEphemeralTcpListener();
        try
        {
            var wait = PortUtils.WaitForPortFreeAsync(port, TimeSpan.FromSeconds(5));
            await Task.Delay(250);
            await wait.IsCompleted.Should().BeFalse();

            listener.Stop();
            var free = await wait;
            await free.Should().BeTrue();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Test]
    public async Task WaitForPortFreeAsync_FreePort_ReturnsTrueImmediately()
    {
        var port = AllocateAndReleaseLoopbackPort();
        var free = await PortUtils.WaitForPortFreeAsync(port, TimeSpan.FromSeconds(2));
        await free.Should().BeTrue();
    }

    [Test]
    public async Task WaitForPortsFreeAsync_WaitsForAllPortsAndIgnoresZero()
    {
        var (tcp, tcpPort) = BindFreeNonEphemeralTcpListener();
        var (udp, udpPort) = BindFreeNonEphemeralUdpClient();
        try
        {
            var whileBothBusy = await PortUtils.WaitForPortsFreeAsync([tcpPort, udpPort], TimeSpan.FromMilliseconds(300));
            await whileBothBusy.Should().BeFalse();

            var wait = PortUtils.WaitForPortsFreeAsync([0, tcpPort, udpPort], TimeSpan.FromSeconds(10));
            await Task.Delay(200);
            tcp.Stop();
            await Task.Delay(200);
            await wait.IsCompleted.Should().BeFalse();

            udp.Dispose();
            var allFree = await wait;
            await allFree.Should().BeTrue();
        }
        finally
        {
            tcp.Stop();
            udp.Dispose();
        }
    }

    [Test]
    public async Task WaitForPortsFreeAsync_EmptyOrZeroOnly_ReturnsTrue()
    {
        await (await PortUtils.WaitForPortsFreeAsync([], TimeSpan.Zero)).Should().BeTrue();
        await (await PortUtils.WaitForPortsFreeAsync([0, -5, 70000], TimeSpan.Zero)).Should().BeTrue();
        await (await Utils.WaitForPortsFreeAsync([], TimeSpan.Zero)).Should().BeTrue();
    }

    [Test]
    public async Task WaitForPortFreeAsync_Cancelled_ReturnsFalseWithoutThrowing()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var free = await PortUtils.WaitForPortFreeAsync(port, TimeSpan.FromSeconds(5), cts.Token);
            await free.Should().BeFalse();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Test]
    public async Task GetFreeLoopbackPort_AvoidsOccupiedAndReservedPorts()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var tcpPort = ((IPEndPoint)tcp.LocalEndpoint).Port;
        var udpPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        var excluded = new HashSet<int> { tcpPort, udpPort };
        await PortUtils.CanBindLoopbackPort(tcpPort).Should().BeFalse();
        await PortUtils.CanBindLoopbackPort(udpPort).Should().BeFalse();
        var first = PortUtils.GetFreeLoopbackPort(tcpPort, excluded);
        excluded.Add(first);
        var second = PortUtils.GetFreeLoopbackPort(first, excluded);
        await excluded.Contains(second).Should().BeFalse();
        await PortUtils.CanBindLoopbackPort(second).Should().BeTrue();
    }

    [Test]
    public async Task GetFreePort_WhenDefaultIsTcpOccupied_ReturnsAnotherFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var occupied = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            var port = Utils.GetFreePort(occupied);
            await (port != occupied).Should().BeTrue();
            await PortUtils.IsValidPort(port).Should().BeTrue();
            await PortUtils.IsPortInUse(port).Should().BeFalse();
            AssertTcpAndUdpBindable(port);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Test]
    public async Task GetFreePort_WhenDefaultIsUdpOccupied_ReturnsAnotherFreePort()
    {
        var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var occupied = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        try
        {
            var port = PortUtils.GetFreePort(occupied);
            await (port != occupied).Should().BeTrue();
            await PortUtils.IsValidPort(port).Should().BeTrue();
            await PortUtils.IsPortInUse(port).Should().BeFalse();
            AssertTcpAndUdpBindable(port);
        }
        finally
        {
            udp.Dispose();
        }
    }

    [Test]
    public async Task GetFreePort_WhenDefaultIsFree_KeepsIt()
    {
        var expected = AllocateAndReleaseLoopbackPort();
        var port = Utils.GetFreePort(expected);
        await port.Should().BeEqualTo(expected);
    }

    [Test]
    public async Task GetFreePort_ForZero_ReturnsUsablePort()
    {
        var port = PortUtils.GetFreePort(0);
        await PortUtils.IsValidPort(port).Should().BeTrue();
        await PortUtils.IsPortInUse(port).Should().BeFalse();
        AssertTcpAndUdpBindable(port);
    }

    private static async Task<bool> IsPortFreeAsync(int port, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            if (!PortUtils.IsPortInUse(port))
            {
                return true;
            }
            await Task.Delay(50);
        }
        return !PortUtils.IsPortInUse(port);
    }

    private const int TestPortRangeStart = 22000;
    private const int TestPortRangeCount = 10000;
    private const int TestPortScanAttempts = 200;

    private static (TcpListener Listener, int Port) BindFreeNonEphemeralTcpListener()
    {
        var startOffset = Random.Shared.Next(0, TestPortRangeCount);
        for (var i = 0; i < TestPortScanAttempts; i++)
        {
            var port = TestPortRangeStart + ((startOffset + i) % TestPortRangeCount);
            if (PortUtils.IsPortInUse(port))
            {
                continue;
            }

            var listener = new TcpListener(IPAddress.Loopback, port);
            try
            {
                listener.Start();
                return (listener, port);
            }
            catch (SocketException)
            {
                listener.Stop();
            }
        }

        throw new InvalidOperationException("Unable to bind a free non-ephemeral TCP loopback port.");
    }

    private static (UdpClient Client, int Port) BindFreeNonEphemeralUdpClient()
    {
        var startOffset = Random.Shared.Next(0, TestPortRangeCount);
        for (var i = 0; i < TestPortScanAttempts; i++)
        {
            var port = TestPortRangeStart + ((startOffset + i) % TestPortRangeCount);
            if (PortUtils.IsPortInUse(port))
            {
                continue;
            }

            try
            {
                var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                return (udp, port);
            }
            catch (SocketException)
            {
            }
        }

        throw new InvalidOperationException("Unable to bind a free non-ephemeral UDP loopback port.");
    }

    private static int AllocateAndReleaseLoopbackPort()
    {
        var (listener, port) = BindFreeNonEphemeralTcpListener();
        listener.Stop();
        return port;
    }

    private static void AssertTcpAndUdpBindable(int port)
    {
        var tcp = new TcpListener(IPAddress.Loopback, port);
        tcp.Start();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        }
        finally
        {
            tcp.Stop();
        }
    }
}
