#nullable enable
namespace ServiceLib.V2Flux.Runtime;

/// <summary>Tracks the controller change independently of the on-disk files.</summary>
internal sealed class MihomoConfigSwitch(string previousYaml, Func<string, Task<RetResult>> reload)
{
    private bool _sent;

    internal Task<RetResult> ApplyAsync(string yaml)
    {
        // A missing response does not imply the old rules are still active.
        _sent = true;
        return reload(yaml);
    }

    internal async Task<bool> RestoreAsync()
    {
        if (!_sent)
        {
            return true;
        }
        var result = await reload(previousYaml);
        if (!result.Success)
        {
            Logging.SaveLog($"CoreHandler: hot-switch rollback could not restore Mihomo runtime: {result.Msg}");
            return false;
        }
        _sent = false;
        return true;
    }
}
