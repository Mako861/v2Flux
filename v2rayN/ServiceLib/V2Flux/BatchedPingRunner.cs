#nullable enable
using System.Diagnostics;

namespace ServiceLib.V2Flux;

public sealed record PingBatchProgress(int Completed, int Total);

public sealed record PingBatchItemResult<T>(T Item, int ElapsedMs, bool Succeeded);

/// <summary>
/// Runs ping probes with bounded concurrency (default max 10 concurrent) and starts
/// each item's Stopwatch strictly when a worker takes the item so queue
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

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);
        var limit = maxConcurrency;
        var results = new PingBatchItemResult<T>[items.Count];
        var completed = 0;
        var total = items.Count;

        var nextIndex = -1;
        var workerCount = Math.Min(limit, total);
        var workers = new Task[workerCount];
        for (var worker = 0; worker < workerCount; worker++)
        {
            workers[worker] = RunWorkerAsync();
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
        return results;

        async Task RunWorkerAsync()
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = Interlocked.Increment(ref nextIndex);
                if (index >= total) return;
                var item = items[index];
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
                }

                results[index] = new PingBatchItemResult<T>(item, (int)sw.ElapsedMilliseconds, succeeded);
                var done = Interlocked.Increment(ref completed);
                progress?.Report(new PingBatchProgress(done, total));
            }
        }
    }
}
