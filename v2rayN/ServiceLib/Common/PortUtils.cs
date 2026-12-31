namespace ServiceLib.Common;

/// <summary>
/// Port availability helpers shared by core start/stop paths and tests.
/// A port is "in use" when the OS reports a TCP/UDP listener, a TCP connection
/// that still owns the local port, or (for callers that need to bind) when
/// the socket tables cannot be trusted. TIME_WAIT connections are ignored:
/// they belong to no process and the port can already be bound again, so
/// counting them would stall a restart after active proxy traffic for up to
/// two minutes.
/// </summary>
public static class PortUtils
{
    private static readonly string _tag = "PortUtils";
    private const int MinPort = 1;
    private const int MaxPort = 65535;
    private const int FallbackPort = 59090;
    private const int PollIntervalMs = 150;

    public static bool IsValidPort(int port) => port is >= MinPort and <= MaxPort;

    /// <summary>
    /// Checks whether <paramref name="port" /> is currently occupied.
    /// Returns false for 0 and out-of-range values. Never throws.
    /// </summary>
    public static bool IsPortInUse(int port)
    {
        if (!IsValidPort(port))
        {
            return false;
        }

        try
        {
            var (endpoints, connections) = Utils.GetActiveNetworkInfo();

            // TCP listeners and UDP listeners (bound/connected UDP sockets).
            if (endpoints.Exists(it => it.Port == port))
            {
                return true;
            }

            // TCP connections that still own the local port. TIME_WAIT is
            // excluded on purpose: the closing side is done and the port can be
            // rebound immediately (verified on Linux; .NET sets SO_REUSEADDR).
            if (connections.Exists(it => it.LocalEndPoint.Port == port && IsConnectionHoldingPort(it.State)))
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        return false;
    }

    private static bool IsConnectionHoldingPort(TcpState state)
        => state is not (TcpState.TimeWait or TcpState.Closed or TcpState.DeleteTcb);

    /// <summary>
    /// Waits until <paramref name="port" /> is free or <paramref name="timeout" />
    /// elapses. Polls every ~150 ms. Returns false on timeout, cancellation or
    /// any unexpected error; never throws.
    /// </summary>
    public static Task<bool> WaitForPortFreeAsync(int port, TimeSpan timeout, CancellationToken cancellationToken = default)
        => WaitForPortsFreeAsync([port], timeout, cancellationToken);

    /// <summary>
    /// Waits until every valid port in <paramref name="ports" /> is free or
    /// <paramref name="timeout" /> elapses. Port 0 and out-of-range values are
    /// ignored (they are never "busy"). Polls every ~150 ms. Returns false on
    /// timeout, cancellation or any unexpected error; never throws.
    /// </summary>
    public static async Task<bool> WaitForPortsFreeAsync(IEnumerable<int> ports, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        try
        {
            if (ports is null)
            {
                return true;
            }

            var targets = ports.Where(IsValidPort).Distinct().ToArray();
            if (targets.Length == 0)
            {
                return true;
            }

            var watch = Stopwatch.StartNew();
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return false;
                }

                if (!targets.Any(IsPortInUse))
                {
                    return true;
                }

                var remaining = timeout - watch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    return false;
                }

                var delayMs = (int)Math.Clamp(remaining.TotalMilliseconds, 1, PollIntervalMs);
                try
                {
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
            return false;
        }
    }

    /// <summary>
    /// Returns <paramref name="defaultPort" /> when it is free for both TCP and
    /// UDP; otherwise an OS-assigned free port, and as a last resort the first
    /// free port at or above 59090. Never returns a port that is known to be
    /// occupied. The result is still subject to the usual bind race.
    /// </summary>
    public static int GetFreePort(int defaultPort)
    {
        try
        {
            if (IsValidPort(defaultPort) && !IsPortInUse(defaultPort))
            {
                return defaultPort;
            }

            // Ask the OS for an ephemeral TCP port, then verify it: the probe
            // listener is already closed, so the port must be checked against
            // both TCP and UDP before it is handed out.
            for (var attempt = 0; attempt < 16; attempt++)
            {
                var candidate = AllocateEphemeralTcpPort();
                if (IsValidPort(candidate) && !IsPortInUse(candidate))
                {
                    return candidate;
                }
            }

            // Deterministic fallback: scan upward from the historical default.
            for (var candidate = FallbackPort; candidate <= MaxPort; candidate++)
            {
                if (!IsPortInUse(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }

        Logging.SaveLog($"{_tag}: could not find a free port; falling back to {FallbackPort}");
        return FallbackPort;
    }

    /// <summary>Checks actual IPv4 loopback bindability for both TCP and UDP.</summary>
    public static bool CanBindLoopbackPort(int port)
    {
        if (!IsValidPort(port) || IsPortInUse(port))
        {
            return false;
        }
        try
        {
            using var tcp = new TcpListener(IPAddress.Loopback, port);
            using var udp = new UdpClient();
            // Windows can reject a bind even when the port tables contain no
            // listener (for example an excluded port range).
            tcp.Start();
            udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>Allocates a bindable loopback port without reusing reserved runtime ports.</summary>
    public static int GetFreeLoopbackPort(int preferredPort, IReadOnlySet<int> excludedPorts)
    {
        bool IsAvailable(int port) => !excludedPorts.Contains(port) && CanBindLoopbackPort(port);
        if (IsAvailable(preferredPort))
        {
            return preferredPort;
        }

        // Scan a small non-ephemeral range right above preferredPort first to avoid
        // Windows excluded port ranges (Hyper-V/WSL2/VMware) in 49152..65535.
        var localMax = Math.Min(MaxPort, preferredPort + 64);
        for (var candidate = preferredPort + 1; candidate <= localMax; candidate++)
        {
            if (IsAvailable(candidate))
            {
                return candidate;
            }
        }

        for (var attempt = 0; attempt < 32; attempt++)
        {
            var candidate = AllocateEphemeralTcpPort();
            if (IsAvailable(candidate))
            {
                return candidate;
            }
        }

        for (var candidate = 20000; candidate <= 25000; candidate++)
        {
            if (IsAvailable(candidate))
            {
                return candidate;
            }
        }
        throw new InvalidOperationException("Unable to allocate a free v2Flux loopback port.");
    }

    private static int AllocateEphemeralTcpPort()
    {
        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            try
            {
                listener?.Stop();
            }
            catch
            {
                // The OS releases the listening socket on close anyway.
            }
        }
    }
}
