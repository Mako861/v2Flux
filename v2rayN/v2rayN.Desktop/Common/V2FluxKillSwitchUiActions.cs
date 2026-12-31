#nullable enable
using ServiceLib.V2Flux;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Shared UI helper for disarming the hard kill switch so all entry points
/// consistently disable controls, notify the user, and refresh status.
/// </summary>
internal static class V2FluxKillSwitchUiActions
{
    internal static async Task DisarmAsync(IEnumerable<Control>? controlsToDisable = null, Action? afterRefresh = null)
    {
        var controls = controlsToDisable?.Where(c => c is not null).ToArray() ?? [];
        foreach (var control in controls)
        {
            control.IsEnabled = false;
        }

        try
        {
            var result = await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
            NoticeManager.Instance.Enqueue(result.Success
                ? Loc.Get("V2F_KillOff")
                : Loc.Format("V2F_KillOffFailed", result.Msg));
        }
        catch (Exception ex)
        {
            NoticeManager.Instance.Enqueue(Loc.Format("V2F_KillOffFailed", ex.Message));
        }
        finally
        {
            StatusBarViewModel.Instance.RefreshKillSwitchStatus();
            StatusBarViewModel.Instance.RefreshHealth();
            afterRefresh?.Invoke();
            foreach (var control in controls)
            {
                control.IsEnabled = true;
            }
        }
    }
}
