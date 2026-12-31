#nullable enable
namespace ServiceLib.V2Flux.Runtime;

/// <summary>One queue per CoreManager. Register intent before waiting for the running operation.</summary>
internal sealed class CoreLifecycle
{
    private CancellationTokenSource? _pending;
    private long _generation;
    private long _lastLoadGeneration;
    private int _transitions;
    private int _stops;
    internal bool IsStopping => Volatile.Read(ref _stops) > 0;
    internal bool IsTransitioning => Volatile.Read(ref _transitions) > 0;

    private volatile bool _shuttingDown;

    // Process dispatch and publication must be atomic with cancellation.
    internal object RequestLock { get; } = new();
    internal SemaphoreSlim Gate { get; } = new(1, 1);
    internal long Generation => Interlocked.Read(ref _generation);
    internal long LastLoadGeneration => Interlocked.Read(ref _lastLoadGeneration);
    internal bool ShuttingDown => _shuttingDown;

    internal void CancelPendingLoad(bool shutdown = false)
    {
        lock (RequestLock)
        {
            _shuttingDown |= shutdown;
            InvalidateLoad();
        }
    }

    private long InvalidateLoad()
    {
        var generation = Interlocked.Increment(ref _generation);
        _pending?.Cancel();
        return generation;
    }

    internal async Task<Load?> BeginLoadAsync(long? expectedGeneration)
    {
        CancellationTokenSource source;
        long generation;
        Task turn;
        lock (RequestLock)
        {
            if (_shuttingDown || (expectedGeneration is long expected && expected != _generation))
            {
                return null;
            }
            generation = InvalidateLoad();
            Interlocked.Increment(ref _transitions);
            _pending = source = new CancellationTokenSource();
            turn = Gate.WaitAsync(source.Token);
        }
        try
        {
            await turn;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // A cancelled waiter never owned the gate.
            Forget(source);
            return null;
        }
        // Release can win the semaphore race even after cancellation was
        // requested. In that case this waiter owns the gate and must release it.
        var load = new Load(this, generation, source);
        if (!source.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _lastLoadGeneration, generation);
            return load;
        }
        load.Dispose();
        return null;
    }

    private void Forget(CancellationTokenSource source)
    {
        lock (RequestLock)
        {
            if (ReferenceEquals(_pending, source)) _pending = null;
            source.Dispose();
            Interlocked.Decrement(ref _transitions);
        }
    }

    internal sealed class Load(CoreLifecycle owner, long generation, CancellationTokenSource source) : IDisposable
    {
        internal long Generation => generation;
        internal CancellationToken Token => source.Token;

        // Serialize the last cancellation check and publication with OFF,
        // shutdown and newer loads. Never await inside this critical section.
        internal void Publish(Action publish)
        {
            lock (owner.RequestLock)
            {
                Token.ThrowIfCancellationRequested();
                publish();
            }
        }

        public void Dispose()
        {
            owner.Forget(source);
            owner.Gate.Release();
        }
    }

    internal void FinishStop()
    {
        Interlocked.Decrement(ref _transitions);
        Interlocked.Decrement(ref _stops);
        Gate.Release();
    }

    internal Task QueueStopAsync()
    {
        lock (RequestLock)
        {
            // Reserve the stop before cancellation can trigger another load.
            Interlocked.Increment(ref _transitions);
            Interlocked.Increment(ref _stops);
            var turn = Gate.WaitAsync();
            InvalidateLoad();
            return turn;
        }
    }
}
