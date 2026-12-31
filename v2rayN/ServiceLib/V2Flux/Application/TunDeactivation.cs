#nullable enable
namespace ServiceLib.V2Flux.Application;

internal enum TunDeactivationStatus { Disconnected, Cancelled, Superseded, Failed }

internal readonly record struct TunDeactivationResult(TunDeactivationStatus Status, string? Message = null);

internal static class TunDeactivation
{
    internal static async Task<TunDeactivationResult> DisableAsync(TunIntent intent, TunIntentSnapshot request,
        bool confirm, Func<Task<bool>> requestConfirmation, Func<Task<ConnectionResult>> disconnect)
    {
        if (confirm && !await requestConfirmation())
        {
            return new(TunDeactivationStatus.Cancelled);
        }
        if (intent.Current != request)
        {
            return new(TunDeactivationStatus.Superseded);
        }
        var result = await disconnect();
        if (result.Outcome != ConnectionOutcome.Disconnected)
        {
            return new(TunDeactivationStatus.Failed, result.Message);
        }
        return new(intent.Current.Desired ? TunDeactivationStatus.Superseded : TunDeactivationStatus.Disconnected);
    }
}
