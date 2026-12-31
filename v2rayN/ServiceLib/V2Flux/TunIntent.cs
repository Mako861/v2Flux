#nullable enable
namespace ServiceLib.V2Flux;

public readonly record struct TunIntentSnapshot(long Revision, bool Desired);

/// <summary>Tracks the latest switch request independently of persisted and running state.</summary>
public sealed class TunIntent(bool initial)
{
    private readonly object _gate = new();
    private TunIntentSnapshot _current = new(0, initial);

    public TunIntentSnapshot Current
    {
        get { lock (_gate) return _current; }
    }

    public bool TryRequest(bool desired, long? expectedRevision = null)
    {
        lock (_gate)
        {
            if (expectedRevision is { } revision && revision != _current.Revision)
            {
                return false;
            }
            if (_current.Desired != desired) _current = new(_current.Revision + 1, desired);
            return true;
        }
    }

    public bool CanReloadExistingTunnel(bool persisted, bool transitionBusy, long expectedRevision)
    {
        lock (_gate)
            return persisted && !transitionBusy && _current.Desired && _current.Revision == expectedRevision;
    }

    /// <summary>A failed or cancelled transition may only restore its own request.</summary>
    public bool TryRestore(TunIntentSnapshot request, bool persisted)
    {
        lock (_gate)
        {
            if (_current != request)
            {
                return false;
            }
            _current = new(request.Revision, persisted);
            return true;
        }
    }
}
