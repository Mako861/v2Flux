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

    [Test]
    public async Task HungControllerSocketReturnsFalseWithinTimeout()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var acceptCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var acceptTask = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(acceptCts.Token);
                await Task.Delay(Timeout.Infinite, acceptCts.Token);
            }
            catch (OperationCanceledException) { }
        });

        try
        {
            var ok = await CoreReadiness.ProbeControllerHttpAsync(port, "test-secret", TimeSpan.FromMilliseconds(250), CancellationToken.None);
            await Assert.That(ok).IsFalse();
        }
        finally
        {
            acceptCts.Cancel();
            await acceptTask;
        }
    }

    [Test]
    public async Task HealthyControllerHttpReturnsTrue()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer);
            var response = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
            await stream.WriteAsync(response);
            await stream.FlushAsync();
        });

        var ok = await CoreReadiness.ProbeControllerHttpAsync(port, "test-secret", TimeSpan.FromSeconds(2), CancellationToken.None);
        await serverTask;
        await Assert.That(ok).IsTrue();
    }
}
