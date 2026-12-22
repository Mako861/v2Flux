using System.Net;
using System.Net.Sockets;
using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class CoreReadinessTests
{
    [Test]
    public async Task IgnoresNonPositivePorts()
    {
        await Assert.That(await CoreReadiness.WaitForPortsFreeAsync([0, -1], TimeSpan.Zero)).IsTrue();
    }

    [Test]
    public async Task OccupiedPortFailsReadiness()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await Assert.That(CoreReadiness.IsPortFree(port)).IsFalse();
        await Assert.That(await CoreReadiness.WaitForPortsFreeAsync([port], TimeSpan.Zero)).IsFalse();
    }

    [Test]
    public async Task PortWaitObservesCancellation()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();
        var wait = CoreReadiness.WaitForPortsFreeAsync([port], TimeSpan.FromSeconds(5), cts.Token);
        cts.Cancel();

        bool canceled = false;
        try
        {
            await wait;
        }
        catch (OperationCanceledException ex)
        {
            canceled = ex.CancellationToken == cts.Token;
        }
        await Assert.That(canceled).IsTrue();
    }

    [Test]
    public async Task ExitedPairFailsTunReadiness()
    {
        await Assert.That(await CoreReadiness.WaitForManagedTunAsync(CancellationToken.None, () => false)).IsFalse();
    }
}
