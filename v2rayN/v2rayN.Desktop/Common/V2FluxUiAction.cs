using System.Runtime.CompilerServices;

namespace v2rayN.Desktop.Common;

internal static class V2FluxUiAction
{
    internal static void Dispatch(Func<Task> action, [CallerMemberName] string caller = "")
        => _ = RunAsync(action, caller);

    internal static async Task RunAsync(Func<Task> action, [CallerMemberName] string caller = "")
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) { /* Expected cancellation from UI action dispatch. */ }
        catch (Exception ex)
        {
            Logging.SaveLog($"UI action failed ({caller})", ex);
        }
    }

    internal static async Task ExitAsync(Func<Task> closeGuard, Func<Task> exit, Action shutdown)
    {
        try
        {
            await RunAsync(closeGuard);
            await RunAsync(exit);
        }
        finally
        {
            shutdown();
        }
    }
}
