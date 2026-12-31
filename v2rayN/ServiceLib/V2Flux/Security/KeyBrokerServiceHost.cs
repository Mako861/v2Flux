#nullable enable
namespace ServiceLib.V2Flux.Security;

/// <summary>
/// Entry point for the OS-specific App-Bound key broker service (`v2Flux --key-broker-service`).
/// </summary>
public static class KeyBrokerServiceHost
{
    public static bool IsBrokerInvocation(string[]? args)
        => args is { Length: > 0 } && args.Contains(SecurityProtocol.BrokerCliArg, StringComparer.Ordinal);

    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            return await WindowsAppBoundBrokerServer.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        if (OperatingSystem.IsLinux())
        {
            return await LinuxAppBoundBrokerServer.RunAsync(cancellationToken).ConfigureAwait(false);
        }
        return 1;
    }
}
