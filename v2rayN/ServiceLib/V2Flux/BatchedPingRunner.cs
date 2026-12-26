using System.Diagnostics;

namespace ServiceLib.V2Flux;

public sealed record PingBatchProgress(int Completed, int Total);

public sealed record PingBatchItemResult<T>(T Item, int ElapsedMs, bool Succeeded);

/// <summary>
/// Runs ping probes in bounded batches (default max 10 concurrent) and starts
/// each item's Stopwatch strictly after acquiring a SemaphoreSlim slot so queue
/// wait time never inflates measured latency.
/// </summary>
public static class BatchedPingRunner
{
    public const int DefaultMaxConcurrency = 10;

    public static async Task<IReadOnlyList<PingBatchItemResult<T>>> RunAsync<T>(
        IReadOnlyList<T> items,
        Func<T, CancellationToken, Task<bool>> probeAsync,
        int maxConcurrency = DefaultMaxConcurrency,
        IProgress<PingBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return [];
        }

        var limit = Math.Clamp(maxConcurrency, 1, DefaultMaxConcurrency);
        var results = new PingBatchItemResult<T>[items.Count];
        var completed = 0;
        var total = items.Count;

        using var semaphore = new SemaphoreSlim(limit, limit);
        var tasks = new Task[total];

        for (var i = 0; i < total; i++)
        {
            var index = i;
            var item = items[index];
            tasks[index] = Task.Run(async () =>
            {
                await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                var sw = new Stopwatch();
                var succeeded = false;
                try
                {
                    sw.Start();
                    succeeded = await probeAsync(item, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    sw.Stop();
                    semaphore.Release();
                }

                results[index] = new PingBatchItemResult<T>(item, (int)sw.ElapsedMilliseconds, succeeded);
                var done = Interlocked.Increment(ref completed);
                progress?.Report(new PingBatchProgress(done, total));
            }, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }
}
