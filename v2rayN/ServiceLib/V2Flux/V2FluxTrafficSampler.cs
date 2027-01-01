#nullable enable
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ServiceLib.V2Flux;

/// <summary>
/// Streams live up/down throughput from Mihomo's external-controller /traffic endpoint
/// using the active managed plan port and secret (no Xray gRPC stats API required).
/// </summary>
public sealed class V2FluxTrafficSampler : IDisposable
{
    private readonly Action<long, long, bool> _onSample;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private Task? _loopTask;
    private bool _disposed;

    /// <param name="onSample">Callback invoked with (downBytesPerSec, upBytesPerSec, isMihomoActive).</param>
    public V2FluxTrafficSampler(Action<long, long, bool> onSample)
    {
        _onSample = onSample;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _loopTask is not null)
            {
                return;
            }
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var wasActive = false;

        try
        {
            while (!token.IsCancellationRequested)
        {
            var port = V2FluxHost.Plan.ClashControllerPort;
            var secret = V2FluxHost.Plan.ClashControllerSecret;
            if (port is not int controllerPort || controllerPort <= 0)
            {
                if (wasActive)
                {
                    wasActive = false;
                    _onSample(0, 0, false);
                }
                await DelayQuietly(1000, token).ConfigureAwait(false);
                continue;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"http://{Global.Loopback}:{controllerPort}/traffic");
                if (!string.IsNullOrEmpty(secret))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                }

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    if (wasActive)
                    {
                        wasActive = false;
                        _onSample(0, 0, false);
                    }
                    await DelayQuietly(1500, token).ConfigureAwait(false);
                    continue;
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                using var reader = new StreamReader(stream);
                wasActive = true;

                while (!token.IsCancellationRequested)
                {
                    // Bail out quickly if the active controller port changed.
                    if (V2FluxHost.Plan.ClashControllerPort != controllerPort)
                    {
                        break;
                    }

                    var line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    if (TryParseTrafficLine(line, out var down, out var up))
                    {
                        _onSample(down, up, true);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                if (wasActive)
                {
                    wasActive = false;
                    _onSample(0, 0, false);
                }
                await DelayQuietly(1500, token).ConfigureAwait(false);
            }
        }
        }
        finally
        {
            lock (_gate)
            {
                _loopTask = null;
                if (_disposed)
                {
                    try { _cts.Dispose(); } catch { }
                }
            }
        }
    }

    public static bool TryParseTrafficLine(string jsonLine, out long downBytesPerSec, out long upBytesPerSec)
    {
        downBytesPerSec = 0;
        upBytesPerSec = 0;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }
            if (root.TryGetProperty("down", out var downProp) && downProp.TryGetInt64(out var d))
            {
                downBytesPerSec = Math.Max(0, d);
            }
            if (root.TryGetProperty("up", out var upProp) && upProp.TryGetInt64(out var u))
            {
                upBytesPerSec = Math.Max(0, u);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatSpeed(long bytesPerSec)
    {
        if (bytesPerSec <= 0)
        {
            return "0 Б/с";
        }
        if (bytesPerSec < 1024)
        {
            return $"{bytesPerSec} Б/с";
        }
        var kb = bytesPerSec / 1024d;
        if (kb < 1024)
        {
            return $"{kb.ToString("0.#", CultureInfo.InvariantCulture)} КБ/с";
        }
        var mb = kb / 1024d;
        if (mb < 1024)
        {
            return $"{mb.ToString("0.##", CultureInfo.InvariantCulture)} МБ/с";
        }
        var gb = mb / 1024d;
        return $"{gb.ToString("0.##", CultureInfo.InvariantCulture)} ГБ/с";
    }

    private static async Task DelayQuietly(int ms, CancellationToken token)
    {
        try
        {
            await Task.Delay(ms, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on dispose.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            try
            {
                _cts.Cancel();
                if (_loopTask is null)
                {
                    _cts.Dispose();
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}
