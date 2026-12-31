#nullable enable
namespace ServiceLib.V2Flux;

/// <summary>Runs one reload at a time and coalesces requests without a gap in busy state.</summary>
public sealed class ReloadCoordinator
{
    private readonly object _gate = new();
    private bool _running;
    private bool _pending;

    public async Task RunAsync(bool startup, Func<bool, Task> reload, Action<bool> setBusy)
    {
        lock (_gate)
        {
            if (_running)
            {
                _pending = true;
                return;
            }
            _running = true;
        }

        var busySet = false;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        try
        {
            while (true)
            {
                // Invoke external callbacks outside _gate to avoid lock inversion
                // and never leave _running stuck true if setBusy(true) throws.
                setBusy(true);
                busySet = true;

                while (true)
                {
                    failure = null;
                    try { await reload(startup); }
                    catch (Exception ex) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
                    startup = false;
                    lock (_gate)
                    {
                        if (_pending)
                        {
                            _pending = false;
                            continue;
                        }
                        break;
                    }
                }

                // Clear busy while still holding _running so a concurrent caller cannot
                // overlap setBusy(true) with this setBusy(false).
                busySet = false;
                setBusy(false);

                lock (_gate)
                {
                    if (_pending)
                    {
                        _pending = false;
                        continue;
                    }
                    _running = false;
                    break;
                }
            }
        }
        finally
        {
            if (busySet)
            {
                try { setBusy(false); }
                catch (Exception ex) { failure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            }
            lock (_gate)
            {
                if (_running)
                {
                    _pending = false;
                    _running = false;
                }
            }
        }
        failure?.Throw();
    }
}
