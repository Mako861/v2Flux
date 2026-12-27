using CliWrap;
using CliWrap.Exceptions;

namespace ServiceLib.V2Flux.Runtime;

internal static class V2FluxTunCleanup
{
    internal static string DeviceId(string name)
    {
        var guid = new Guid(MD5.HashData(Encoding.UTF8.GetBytes(name)));
        return $@"SWD\Wintun\{guid:B}";
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<bool> RemoveTunDevicesAsync()
    {
        var targets = TunInterfaceProbe.GetPresentAdaptersInManagedApi(
            [V2FluxConstants.TunDeviceName, "wintunsingbox_tun", "xray_tun"]);
        if (targets.Length == 0)
        {
            return false;
        }
        await Task.WhenAll(targets.Select(RemoveAsync));
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static async Task RemoveAsync(string name)
    {
        const int noSuchDevice = unchecked((int)0xE000020B);
        try
        {
            await Cli.Wrap(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
                .WithArguments(["/remove-device", DeviceId(name)])
                .ExecuteAsync();
        }
        catch (CommandExecutionException ex) when (ex.ExitCode == noSuchDevice)
        {
            // Previous runs may have used a different adapter.
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(V2FluxTunCleanup), ex);
        }
    }
}
