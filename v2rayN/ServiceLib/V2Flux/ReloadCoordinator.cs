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
            setBusy(true);
        }

        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        while (true)
        {
            try { await reload(startup); }
            catch (Exception ex) { failure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            startup = false;
            lock (_gate)
            {
                if (_pending)
                {
                    _pending = false;
                    continue;
                }
                _running = false;
                setBusy(false);
                break;
            }
        }
        failure?.Throw();
    }
}
