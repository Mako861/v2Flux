using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

public class WaveDSettingsAndHelpersTests
{
    [Test]
    [Arguments(0)]
    [Arguments(-1)]
    public async Task SettingsBatchCommitsOnlyOnSuccessAndKeepsUnrelatedEdits(int status)
    {
        var live = new Config
        {
            Inbound = [new InItem { LocalPort = 10808 }],
            TunModeItem = new TunModeItem { Mtu = 1500 },
            V2FluxItem = new V2FluxItem { UserRulesText = "before" }
        };
        var originalTun = live.TunModeItem;
        var result = await ConfigTextHandler.SaveSettingsAsync(live, config =>
        {
            config.Inbound[0].LocalPort = 12001;
            config.TunModeItem.Mtu = 1420;
        }, async candidate =>
        {
            await Assert.That(candidate.Inbound[0].LocalPort).IsEqualTo(12001);
            await Assert.That(candidate.TunModeItem.Mtu).IsEqualTo(1420);
            await Assert.That(live.Inbound[0].LocalPort).IsEqualTo(10808);
            await Assert.That(live.TunModeItem.Mtu).IsEqualTo(1500);
            live.V2FluxItem.UserRulesText = "during write";
            return status;
        });

        await Assert.That(result).IsEqualTo(status);
        await Assert.That(ReferenceEquals(originalTun, live.TunModeItem)).IsTrue();
        await Assert.That(live.Inbound[0].LocalPort).IsEqualTo(status == 0 ? 12001 : 10808);
        await Assert.That(live.TunModeItem.Mtu).IsEqualTo(status == 0 ? 1420 : 1500);
        await Assert.That(live.V2FluxItem.UserRulesText).IsEqualTo("during write");
    }

    [Test]
    public async Task DefaultSubscriptionModeDefaultsToV2Flux()
    {
        var item = new V2FluxItem();
        await Assert.That(item.DefaultSubscriptionMode).IsEqualTo("v2flux");
    }

    [Test]
    public async Task SubscriptionExpiryReminderEvaluatesAllSevenBucketsAndSuppressesDuplicateBucket()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        await Assert.That(SubscriptionExpiryReminder.Evaluate(0, now, null)).IsNull();
        await Assert.That(SubscriptionExpiryReminder.Evaluate(now.AddDays(4).ToUnixTimeSeconds(), now, null)).IsNull();

        var b3d = SubscriptionExpiryReminder.Evaluate(now.AddHours(60).ToUnixTimeSeconds(), now, null, "Main", "Плановое обновление");
        await Assert.That(b3d?.Bucket).IsEqualTo("3d");
        await Assert.That(b3d?.Announce).IsEqualTo("Плановое обновление");

        var b2d = SubscriptionExpiryReminder.Evaluate(now.AddHours(36).ToUnixTimeSeconds(), now, null);
        await Assert.That(b2d?.Bucket).IsEqualTo("2d");

        var b24h = SubscriptionExpiryReminder.Evaluate(now.AddHours(20).ToUnixTimeSeconds(), now, null);
        await Assert.That(b24h?.Bucket).IsEqualTo("24h");

        // Duplicate bucket suppressed
        await Assert.That(SubscriptionExpiryReminder.Evaluate(now.AddHours(20).ToUnixTimeSeconds(), now, "24h")).IsNull();

        // Escalation to tighter bucket allowed
        var b12h = SubscriptionExpiryReminder.Evaluate(now.AddHours(10).ToUnixTimeSeconds(), now, "24h");
        await Assert.That(b12h?.Bucket).IsEqualTo("12h");

        var b6h = SubscriptionExpiryReminder.Evaluate(now.AddHours(5).ToUnixTimeSeconds(), now, "12h");
        await Assert.That(b6h?.Bucket).IsEqualTo("6h");

        var b3h = SubscriptionExpiryReminder.Evaluate(now.AddHours(2).ToUnixTimeSeconds(), now, "6h");
        await Assert.That(b3h?.Bucket).IsEqualTo("3h");

        var expired = SubscriptionExpiryReminder.Evaluate(now.AddMinutes(-5).ToUnixTimeSeconds(), now, "3h");
        await Assert.That(expired?.Bucket).IsEqualTo("expired");
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    [Test]
    public async Task BatchedPingRunnerCapsConcurrencyAndReportsProgress()
    {
        var items = Enumerable.Range(0, 25).ToList();
        var active = 0;
        var maxActive = 0;
        var lastCompleted = 0;
        var totalSeen = 0;

        var progress = new SyncProgress<PingBatchProgress>(p =>
        {
            int prev;
            do
            {
                prev = Volatile.Read(ref lastCompleted);
                if (p.Completed <= prev) break;
            } while (Interlocked.CompareExchange(ref lastCompleted, p.Completed, prev) != prev);
            Interlocked.Exchange(ref totalSeen, p.Total);
        });

        var results = await BatchedPingRunner.RunAsync(
            items,
            async (item, ct) =>
            {
                var current = Interlocked.Increment(ref active);
                int snapshot;
                do
                {
                    snapshot = Volatile.Read(ref maxActive);
                    if (current <= snapshot) break;
                } while (Interlocked.CompareExchange(ref maxActive, current, snapshot) != snapshot);

                await Task.Delay(15, ct);
                Interlocked.Decrement(ref active);
                return item % 2 == 0;
            },
            maxConcurrency: 10,
            progress: progress);

        await Assert.That(results.Count).IsEqualTo(25);
        await Assert.That(maxActive).IsLessThanOrEqualTo(10);
        for (var i = 0; i < 25; i++)
        {
            await Assert.That(results[i].Item).IsEqualTo(i);
            await Assert.That(results[i].Succeeded).IsEqualTo(i % 2 == 0);
        }
        await Assert.That(totalSeen).IsEqualTo(25);
        await Assert.That(lastCompleted).IsEqualTo(25);
    }

    [Test]
    public async Task BatchedPingRunnerHonorsConcurrencyAboveDefaultWithoutSchedulingEveryItem()
    {
        var items = Enumerable.Range(0, 100).ToArray();
        var active = 0;
        var maxActive = 0;
        var results = await BatchedPingRunner.RunAsync(
            items,
            async (item, ct) =>
            {
                var now = Interlocked.Increment(ref active);
                int seen;
                do
                {
                    seen = Volatile.Read(ref maxActive);
                    if (now <= seen) break;
                } while (Interlocked.CompareExchange(ref maxActive, now, seen) != seen);
                try
                {
                    await Task.Delay(1, ct);
                    return true;
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            maxConcurrency: 16);

        await Assert.That(results.Count).IsEqualTo(items.Length);
        await Assert.That(maxActive).IsEqualTo(16);
    }

    [Test]
    public async Task BatchedPingRunnerRejectsNonPositiveConcurrency()
    {
        await Assert.That(async () => await BatchedPingRunner.RunAsync(
            new[] { 1 }, (_, _) => Task.FromResult(true), maxConcurrency: 0))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task BatchedPingRunnerSupportsCancellation()
    {
        var items = Enumerable.Range(0, 20).ToList();
        using var cts = new CancellationTokenSource();
        var started = 0;

        var threw = false;
        try
        {
            await BatchedPingRunner.RunAsync(
                items,
                async (_, ct) =>
                {
                    if (Interlocked.Increment(ref started) >= 3)
                    {
                        cts.Cancel();
                    }
                    await Task.Delay(100, ct);
                    return true;
                },
                maxConcurrency: 2,
                cancellationToken: cts.Token);
        }
        catch (OperationCanceledException)
        {
            threw = true;
        }

        await Assert.That(threw).IsTrue();
        await Assert.That(started).IsLessThan(20);
    }
}
