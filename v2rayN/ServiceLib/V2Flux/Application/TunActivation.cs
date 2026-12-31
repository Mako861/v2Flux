#nullable enable
namespace ServiceLib.V2Flux.Application;

internal enum TunActivationResult
{
    Ready,
    Superseded,
    Restarting,
    Denied,
    SaveFailed,
    RestoreFailed
}

internal static class TunActivation
{
    internal static bool HasPrivileges()
        => Utils.IsWindows() ? Utils.IsAdministrator()
            : (Utils.IsLinux() || Utils.IsMacOS())
                && (Environment.IsPrivilegedProcess || AppManager.Instance.LinuxSudoPwd.IsNotEmpty());

    // An elevated process needs the saved ON position. Only interactive
    // activation rolls it back on refusal. Startup retains the user's setting.
    internal static async Task<TunActivationResult> EnableAsync(Config config, TunIntent intent,
        Func<Task<TunActivationResult>> requestPrivileges, Func<Task<int>> save)
    {
        var previous = config.TunModeItem.EnableTun;
        config.TunModeItem.EnableTun = true;
        if (await save() != 0)
        {
            config.TunModeItem.EnableTun = previous;
            return TunActivationResult.SaveFailed;
        }
        if (!intent.Current.Desired)
        {
            return TunActivationResult.Superseded;
        }

        var result = await requestPrivileges();
        if (result == TunActivationResult.Restarting)
        {
            return result;
        }
        if (result == TunActivationResult.Denied)
        {
            config.TunModeItem.EnableTun = previous;
            return await save() == 0 ? result : TunActivationResult.RestoreFailed;
        }
        return intent.Current.Desired ? result : TunActivationResult.Superseded;
    }
}
