namespace v2rayN.Desktop.Common;

// A queued UI update must not run after its view or list has been replaced.
internal sealed class ViewUpdateScope(Func<bool>? isCurrent = null) : IDisposable
{
    private bool _disposed;

    public void Post(Action update)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && (isCurrent is null || isCurrent()))
            {
                update();
            }
        });
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
