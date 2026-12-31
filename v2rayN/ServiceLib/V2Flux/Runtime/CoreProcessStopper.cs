#nullable enable
namespace ServiceLib.V2Flux.Runtime;

// Parallel starts can both fail before their processes are attached to the pair.
// Keep the original handles for the next cleanup, never retry by PID or port.
internal sealed class CoreProcessStopper(Func<ProcessService, Task<bool>> stop)
{
    private readonly HashSet<ProcessService> _pending = [];

    internal bool HasPending
    {
        get { lock (_pending) return _pending.Count != 0; }
    }

    internal async Task<bool> StopAsync(ProcessService? process)
    {
        if (process is null)
        {
            return true;
        }
        try
        {
            if (await stop(process))
            {
                lock (_pending) _pending.Remove(process);
                process.Dispose();
                return true;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(CoreProcessStopper), ex);
        }
        lock (_pending) _pending.Add(process);
        return false;
    }

    // Only the lifecycle gate owner starts a cleanup pass.
    internal async Task<bool> StopPairAsync(ProcessService? main, ProcessService? pre)
    {
        var targets = new HashSet<ProcessService>(ReferenceEqualityComparer.Instance);
        lock (_pending)
        {
            foreach (var pending in _pending)
            {
                targets.Add(pending);
            }
        }
        if (main is not null) targets.Add(main);
        if (pre is not null) targets.Add(pre);
        await Task.WhenAll(targets.Select(StopAsync));
        return !HasPending;
    }
}
