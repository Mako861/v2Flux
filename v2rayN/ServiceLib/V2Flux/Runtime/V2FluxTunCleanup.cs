#nullable enable
using CliWrap;
using CliWrap.Exceptions;

namespace ServiceLib.V2Flux.Runtime;

internal static class V2FluxTunCleanup
{
    private static readonly TimeSpan RemoveTimeout = TimeSpan.FromSeconds(10);

    internal static string DeviceId(string name)
    {
        var guid = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(name)));
        return $@"SWD\Wintun\{guid:B}";
    }

    internal static string[] DeviceIds(string name)
    {
        var plain = DeviceId(name);
        var prefixed = DeviceId("wintun" + name);
        return string.Equals(plain, prefixed, StringComparison.OrdinalIgnoreCase)
            ? [plain]
            : [plain, prefixed];
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<bool> RemoveTunDevicesAsync(CancellationToken cancellationToken = default, TimeSpan? timeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targets = TunInterfaceProbe.GetPresentAdaptersInManagedApi(
            [V2FluxConstants.TunDeviceName, "wintunsingbox_tun", "xray_tun"]);
        if (targets.Length == 0)
        {
            return false;
        }
        var effectiveTimeout = timeout ?? RemoveTimeout;
        await Task.WhenAll(targets.Select(name => RemoveAsync(name, cancellationToken, effectiveTimeout)));
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static async Task RemoveAsync(string name, CancellationToken cancellationToken, TimeSpan timeout)
    {
        const int noSuchDevice = unchecked((int)0xE000020B);
        foreach (var deviceId in DeviceIds(name))
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await Cli.Wrap(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
                    .WithArguments(["/remove-device", deviceId])
                    .ExecuteAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                Logging.SaveLog($"{nameof(V2FluxTunCleanup)}: pnputil timed out removing {name} ({deviceId}) after {timeout.TotalSeconds:F0} s");
            }
            catch (CommandExecutionException ex) when (ex.ExitCode == noSuchDevice)
            {
                // Previous runs may have used a different adapter or naming formula.
            }
            catch (Exception ex)
            {
                Logging.SaveLog(nameof(V2FluxTunCleanup), ex);
            }
        }
    }
}
