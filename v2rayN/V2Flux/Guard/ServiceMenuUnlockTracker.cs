namespace V2Flux.Guard;

/// <summary>
/// Tracks clicks within a sliding time window to unlock the hidden service
/// settings modal (default: 10 clicks within 30 seconds).
/// </summary>
public sealed class ServiceMenuUnlockTracker
{
    public const int DefaultRequiredClicks = 10;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(30);

    private readonly int _requiredClicks;
    private readonly TimeSpan _window;
    private readonly Queue<DateTimeOffset> _timestamps = new();

    public ServiceMenuUnlockTracker(int requiredClicks = DefaultRequiredClicks, TimeSpan? window = null)
    {
        _requiredClicks = Math.Max(1, requiredClicks);
        _window = window ?? DefaultWindow;
    }

    public bool RegisterClick(DateTimeOffset? now = null)
    {
        var ts = now ?? DateTimeOffset.UtcNow;
        var cutoff = ts - _window;
        while (_timestamps.Count > 0 && _timestamps.Peek() < cutoff)
        {
            _timestamps.Dequeue();
        }
        _timestamps.Enqueue(ts);
        if (_timestamps.Count >= _requiredClicks)
        {
            _timestamps.Clear();
            return true;
        }
        return false;
    }

    public void Reset() => _timestamps.Clear();
}
