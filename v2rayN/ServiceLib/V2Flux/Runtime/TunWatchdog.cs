#nullable enable
using System.Net;
using System.Net.NetworkInformation;

namespace ServiceLib.V2Flux.Runtime;

internal sealed record LocalReadiness(bool Bridge, bool Controller)
{
    internal static LocalReadiness Check(int? bridge, int? controller, IEnumerable<IPEndPoint> listeners)
    {
        bool hasBridge = false, hasController = false;
        foreach (var endpoint in listeners)
        {
            if (!IsLocalListenerAddress(endpoint.Address))
            {
                continue;
            }
            hasBridge |= endpoint.Port == bridge;
            hasController |= endpoint.Port == controller;
            if (hasBridge && hasController)
            {
                break;
            }
        }
        return new(hasBridge, hasController);
    }

    private static bool IsLocalListenerAddress(IPAddress address)
    {
        if (address.Equals(IPAddress.Loopback)
            || address.Equals(IPAddress.Any)
            || address.Equals(IPAddress.IPv6Loopback)
            || address.Equals(IPAddress.IPv6Any))
        {
            return true;
        }
        if (address.IsIPv4MappedToIPv6)
        {
            var v4 = address.MapToIPv4();
            return v4.Equals(IPAddress.Loopback) || v4.Equals(IPAddress.Any);
        }
        return false;
    }
}

/// <summary>One non-overlapping probe loop per running pair. A replacement gets a fresh miss count.</summary>
internal sealed class TunWatchdog : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(10);
    private const int MissLimit = 5;
    private readonly PeriodicTimer _timer = new(Interval);
    private readonly CancellationTokenSource _disposeCts = new();
    private int _misses;
    private const int PortCheckTicks = 10; // 20 seconds at the normal TUN cadence.
    private int _ticksUntilCheck = PortCheckTicks;

    internal void RequestPortCheck() => Interlocked.Exchange(ref _ticksUntilCheck, 0);

    internal bool PortCheckDue(bool tunChanged)
    {
        if (!tunChanged && Interlocked.Decrement(ref _ticksUntilCheck) > 0)
        {
            return false;
        }
        Interlocked.Exchange(ref _ticksUntilCheck, PortCheckTicks);
        return true;
    }

    // The pair is published only after both ports and the rules have been checked.
    private LocalReadiness _ports = new(true, true);
    internal LocalReadiness Ports => Volatile.Read(ref _ports);
    private bool _tunPresent = true;

    private bool RefreshPorts()
    {
        var host = V2FluxHost.Plan;
        LocalReadiness current;
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            current = LocalReadiness.Check(host.RunningBridgePort, host.ClashControllerPort, listeners);
        }
        catch (Exception ex)
        {
            // A probe error must not suppress the TUN loss watchdog.
            if (Ports.Bridge || Ports.Controller) Logging.SaveLog(nameof(TunWatchdog), ex);
            current = new(false, false);
        }
        if (current == Ports)
        {
            return false;
        }
        Volatile.Write(ref _ports, current);
        return true;
    }

    internal async Task RunAsync(DateTime startedAtUtc, Func<bool> enabled, Action changed, Func<Task> confirmLoss)
    {
        while (await _timer.WaitForNextTickAsync())
        {
            try
            {
                if (!enabled())
                {
                    _misses = 0;
                    continue;
                }
                var present = TunInterfaceProbe.IsUp(TunInterfaceProbe.GetActiveTunDeviceName(), fresh: true);
                var tunChanged = present != _tunPresent;
                _tunPresent = present;
                var portsChanged = PortCheckDue(tunChanged) && RefreshPorts();
                if ((portsChanged || tunChanged) && enabled()) changed();
                if (DateTime.UtcNow - startedAtUtc < StartupGrace || !Observe(present))
                {
                    continue;
                }

                // Wait outside the lifecycle gate. A concurrent stop or reload can
                // dispose this timer immediately. The owner rechecks under the gate.
                try
                {
                    await Task.Delay(Interval, _disposeCts.Token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                if (enabled()) await confirmLoss();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(nameof(TunWatchdog), ex);
            }
        }
    }

    internal bool Observe(bool present)
    {
        _misses = present ? 0 : _misses + 1;
        if (_misses < MissLimit)
        {
            return false;
        }
        _misses = 0;
        return true;
    }

    public void Dispose()
    {
        try { _disposeCts.Cancel(); } catch { }
        _timer.Dispose();
        _disposeCts.Dispose();
    }
}
