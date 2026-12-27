namespace ServiceLib.V2Flux.Runtime;

internal static class CoreReadiness
{
    private const string _tag = "CoreHandler";
    private static readonly TimeSpan TunReadyTimeout = TimeSpan.FromSeconds(30);
    private const int TunReadyPollMs = 75;
    private static readonly HttpClient SharedControllerClient = new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>
    /// Waits until the managed TUN adapter really exists. A successful core
    /// start without a TUN interface is not a working VPN (fail-closed model C):
    /// startup fails, the partial pair is stopped and the user gets an error.
    /// The probe bypasses the short cache so a just-created adapter is seen
    /// immediately and the happy path does not wait for the full timeout.
    /// </summary>
    internal static async Task<bool> WaitForManagedTunAsync(CancellationToken token, Func<bool> pairAlive)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TunReadyTimeout)
        {
            token.ThrowIfCancellationRequested();
            // A core that already died (for example Mihomo failed to create
            // the Wintun adapter) will never make TUN appear. Fail immediately
            // and let the caller report the real reason instead of waiting the
            // full timeout and blaming the probe.
            if (!pairAlive())
            {
                return false;
            }
            if (TunInterfaceProbe.IsReady(V2FluxConstants.TunDeviceName))
            {
                return true;
            }
            await Task.Delay(TunReadyPollMs, token);
        }
        return false;
    }

    internal static bool IsPortFree(int port)
        => port <= 0 || PortUtils.CanBindLoopbackPort(port);

    internal static async Task<bool> WaitForPortsFreeAsync(IEnumerable<int> ports, TimeSpan timeout, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var list = ports.Where(p => p > 0).Distinct().ToArray();
        if (list.Length == 0)
        {
            return true;
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (list.All(IsPortFree))
            {
                return true;
            }
            if (watch.Elapsed >= timeout)
            {
                return false;
            }
            await Task.Delay(100, token);
        }
    }

    /// <summary>
    /// Verifies that the bridge/controller ports of the candidate are free.
    /// A busy port after stopping the old pair means an orphaned core or a
    /// foreign process: start is aborted with a clear error instead of letting
    /// the new core fail with a cryptic message or silently reuse a port.
    /// </summary>
    internal static async Task<bool> EnsureStartPortsFreeAsync(CoreConfigContext? preContext, bool managed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var ports = new List<int>();
        if (preContext?.Node.Port is int bridge and > 0) ports.Add(bridge);
        if (managed)
        {
            ports.Add(V2FluxHost.Plan.ClashControllerPort ?? AppManager.Instance.StatePort2);
        }
        if (ports.Count == 0)
        {
            return true;
        }
        if (await WaitForPortsFreeAsync(ports, TimeSpan.FromSeconds(5), token))
        {
            return true;
        }
        var busy = ports.Where(p => !IsPortFree(p)).ToArray();
        Logging.SaveLog($"{_tag}: start aborted, ports still busy after stop: {string.Join(",", busy)}");
        return false;
    }

    internal static async Task<bool> WaitForProxyPort(CoreConfigContext? preContext, bool managed, CancellationToken token, int? portOverride = null)
    {
        token.ThrowIfCancellationRequested();
        if (portOverride is null && preContext?.IsTunEnabled != true)
        {
            return true;
        }

        using var rootCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        rootCts.CancelAfter(Global.LocalFetch);
        var rootToken = rootCts.Token;

        var port = portOverride ?? preContext!.Node.Port;
        // SOCKS5 client greeting: VER=5, NMETHODS=1, METHOD=0x00 (no auth)
        ReadOnlyMemory<byte> greeting = new byte[] { 0x05, 0x01, 0x00 };
        var buf = new byte[2];

        while (!rootToken.IsCancellationRequested)
        {
            using var tcp = new TcpClient();
            using var attemptCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(rootToken, attemptCts.Token);
            var linkedToken = linkedCts.Token;
            try
            {
                await tcp.ConnectAsync(Global.Loopback, port, linkedToken);
                if (managed)
                {
                    // The managed bridge uses username/password auth; a TCP
                    // connect is enough to know Xray is listening. Do not send
                    // an unauthenticated SOCKS greeting to it.
                    return true;
                }

                var stream = tcp.GetStream();

                await stream.WriteAsync(greeting, linkedToken);

                var read = await stream.ReadAsync(buf.AsMemory(0, 2), linkedToken);

                // Server selection: VER=5, METHOD=0x00 — proxy is fully ready
                if (read == 2 && buf[0] == 0x05)
                {
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                if (!rootToken.IsCancellationRequested)
                {
                    if (!await DelayRetryAsync(50, rootToken, token))
                    {
                        Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                        return false;
                    }
                    continue;
                }
                token.ThrowIfCancellationRequested();
                Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                return false;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused)
            {
                // Connection refused, proxy not ready yet, wait 50ms before retrying
                if (!await DelayRetryAsync(50, rootToken, token))
                {
                    Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
            catch
            {
                // Avoid busy-spinning on unexpected connect errors.
                if (!await DelayRetryAsync(50, rootToken, token))
                {
                    Logging.SaveLog($"WaitForProxyPort Timeout waiting for proxy port {port} to be ready.");
                    return false;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return false;
    }

    private static async Task<bool> DelayRetryAsync(int delayMs, CancellationToken rootToken, CancellationToken callerToken)
    {
        try
        {
            await Task.Delay(delayMs, rootToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            callerToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>
    /// Verifies that the local Mihomo controller actually responds to HTTP (not
    /// merely accepts a TCP handshake on a hung socket).
    /// </summary>
    internal static async Task<bool> ProbeControllerHttpAsync(int port, string? secret, TimeSpan timeout, CancellationToken token)
    {
        if (port <= 0)
        {
            return false;
        }
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeoutCts.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/version");
        if (!string.IsNullOrEmpty(secret))
        {
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secret);
        }
        try
        {
            using var response = await SharedControllerClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }
}
