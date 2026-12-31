namespace V2Flux.Guard;

public sealed record GuardHitEntry(
    DateTimeOffset TimestampUtc,
    string Source,
    string Target,
    string Action,
    string Category);

/// <summary>
/// Thread-safe bounded ring buffer holding recent guard detections and
/// intercepted processes/domains for UI display.
/// </summary>
public sealed class GuardHitLog
{
    public const int DefaultCapacity = 50;

    private readonly object _lock = new();
    private readonly int _capacity;
    private readonly LinkedList<GuardHitEntry> _entries = [];

    public event Action? Changed;

    public GuardHitLog(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    public static GuardHitLog Default { get; } = new();

    public void Record(string source, string target, string action, string category)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return;
        }
        var entry = new GuardHitEntry(DateTimeOffset.UtcNow, source, target, action, category);
        lock (_lock)
        {
            _entries.AddFirst(entry);
            while (_entries.Count > _capacity)
            {
                _entries.RemoveLast();
            }
        }
        Changed?.Invoke();
    }

    public IReadOnlyList<GuardHitEntry> GetRecent(int maxCount = DefaultCapacity)
    {
        lock (_lock)
        {
            return _entries.Take(Math.Max(0, maxCount)).ToList();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
        Changed?.Invoke();
    }
}
