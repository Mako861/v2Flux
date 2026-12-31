#nullable enable
namespace ServiceLib.V2Flux.Runtime;

// A retained Mihomo can belong to successive pairs. A queued notification
// carries its original subscription even after the event has been detached.
internal sealed class CoreExitSubscription : IDisposable
{
    private readonly ProcessService _main;
    private readonly ProcessService? _pre;
    private readonly Action<ProcessService, CoreExitSubscription> _notify;
    private int _reported;

    internal CoreExitSubscription(ProcessService main, ProcessService? pre,
        Action<ProcessService, CoreExitSubscription> notify)
    {
        _main = main;
        _pre = pre;
        _notify = notify;
        main.Exited += Report;
        if (pre != null) pre.Exited += Report;
    }

    internal void Report(ProcessService process)
    {
        if (process != _main && process != _pre)
        {
            return;
        }
        if (Interlocked.Exchange(ref _reported, 1) == 0) _notify(process, this);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _reported, 1);
        _main.Exited -= Report;
        if (_pre != null) _pre.Exited -= Report;
    }
}
