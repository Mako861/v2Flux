using System.Net;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Runtime;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

[NotInParallel]
public class Round6ServicesAndWatchersTests
{
    [Test]
    public async Task LocalReadinessCheckAcceptsIpv4Ipv6LoopbackAndDualStackListeners()
    {
        var v6 = LocalReadiness.Check(10880, 19090,
        [
            new IPEndPoint(IPAddress.IPv6Loopback, 10880),
            new IPEndPoint(IPAddress.IPv6Any, 19090),
        ]);
        await Assert.That(v6.Bridge).IsTrue();
        await Assert.That(v6.Controller).IsTrue();

        var mapped = LocalReadiness.Check(10880, 19090,
        [
            new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 10880),
            new IPEndPoint(IPAddress.Any.MapToIPv6(), 19090),
        ]);
        await Assert.That(mapped.Bridge).IsTrue();
        await Assert.That(mapped.Controller).IsTrue();

        var publicOnly = LocalReadiness.Check(10880, 19090,
        [
            new IPEndPoint(IPAddress.Parse("203.0.113.10"), 10880),
            new IPEndPoint(IPAddress.Parse("2001:db8::1"), 19090),
        ]);
        await Assert.That(publicOnly.Bridge).IsFalse();
        await Assert.That(publicOnly.Controller).IsFalse();
    }

    [Test]
    public async Task TrafficSamplerStartAndDisposeAreThreadSafeAndIdempotent()
    {
        using var sampler = new V2FluxTrafficSampler((_, _, _) => { });
        sampler.Dispose();
        sampler.Dispose();
        sampler.Start(); // Must be a safe no-op after Dispose.
        await Task.CompletedTask;
    }

    [Test]
    public async Task ManagedSpeedtestSkipsMalformedJsonValuesAndProtectsOutputFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"v2fl-sp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var badProfilePath = Path.Combine(dir, "bad.json");
        var goodProfilePath = Path.Combine(dir, "good.json");
        var outputPath = Path.Combine(dir, "speedtest.json");
        try
        {
            await File.WriteAllTextAsync(badProfilePath, """{"outbounds":[{"protocol":123,"settings":{"address":456}}]}""");
            await File.WriteAllTextAsync(goodProfilePath, """{"outbounds":[{"tag":"p","protocol":"vless","settings":{"vnext":[{"address":"node.example","port":443,"users":[{"id":"11111111-2222-3333-4444-555555555555"}]}]}}]}""");

            var badProfile = new ProfileItem { IndexId = "bad", ConfigType = EConfigType.Custom, Address = badProfilePath };
            var goodProfile = new ProfileItem { IndexId = "good", ConfigType = EConfigType.Custom, Address = goodProfilePath };

            await Assert.That(V2FluxManagedSpeedtest.TryExtractEndpoint(badProfile, out _, out _)).IsFalse();
            await Assert.That(V2FluxManagedSpeedtest.TryExtractEndpoint(goodProfile, out var addr, out var port)).IsTrue();
            await Assert.That(addr).IsEqualTo("node.example");
            await Assert.That(port).IsEqualTo(443);

            var res = V2FluxManagedSpeedtest.GenerateBatchedXrayConfig(
                [
                    new ServerTestItem { IndexId = "bad", Profile = badProfile },
                    new ServerTestItem { IndexId = "good", Profile = goodProfile },
                ],
                outputPath);

            await Assert.That(res.Success).IsTrue();
            await Assert.That(File.Exists(outputPath)).IsTrue();
            if (!OperatingSystem.IsWindows())
            {
                await Assert.That(File.GetUnixFileMode(outputPath))
                    .IsEqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ProcessKillerTryKillByPidRefusesSelfAndProtectedNames()
    {
        var selfResult = V2FluxProcessKiller.TryKillByPid(Environment.ProcessId);
        await Assert.That(selfResult.Success).IsFalse();

        var protectedResult = V2FluxProcessKiller.TryKillByPid(999999, "xray");
        await Assert.That(protectedResult.Success).IsFalse();
        await Assert.That(protectedResult.Message).Contains("заблокировано");
    }

    [Test]
    public async Task NetworkInterfaceWatcherPreventsResubscribeAfterDisposeAndDropsStaleGeneration()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            ConfigState.Instance.SetCurrent(new Config
            {
                TunModeItem = new TunModeItem { EnableTun = true },
                V2FluxItem = new V2FluxItem { DirectXrayEgress = true }
            });

            var store = new PlanStore();
            var plan = new BridgePlan(10895, "u", "p", 10896, Convert.ToBase64String(new byte[16]), "proxy", "vless", "h", "eth0");
            var state = new PlanState { Plan = plan, ControllerPort = 19095, IsAdapted = true, ProfileId = "p-a" };
            store.Set("m-a", "p-a", state);
            store.MarkPrepared(state);
            store.TryPromote("p-a", 10895, out _);

            long generation = 1;
            var dbEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDb = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var buildCalls = 0;
            using var watcher = new NetworkInterfaceWatcher(
                store,
                detectInterface: () => "wlan0",
                getGeneration: () => Interlocked.Read(ref generation),
                getProfile: async id =>
                {
                    dbEntered.SetResult();
                    await releaseDb.Task;
                    return new ProfileItem { IndexId = id };
                },
                buildAndLoad: (_, _) =>
                {
                    Interlocked.Increment(ref buildCalls);
                    return Task.CompletedTask;
                },
                debounceDelay: TimeSpan.FromMilliseconds(20));

            watcher.UpdateActiveState();
            await Assert.That(watcher.IsSubscribed).IsTrue();

            var switchTask = watcher.CheckAndSwitchAsync();
            await dbEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            // Simulate user activating profile B while profile A DB lookup was in flight.
            Interlocked.Increment(ref generation);
            releaseDb.SetResult();
            await switchTask.WaitAsync(TimeSpan.FromSeconds(3));
            await Assert.That(buildCalls).IsEqualTo(0);

            watcher.Dispose();
            watcher.UpdateActiveState();
            await Assert.That(watcher.IsSubscribed).IsFalse();
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task NetworkInterfaceWatcherRechecksAfterLostWakeupEvent()
    {
        var oldConfig = ConfigState.Instance.Current;
        try
        {
            ConfigState.Instance.SetCurrent(new Config
            {
                TunModeItem = new TunModeItem { EnableTun = true },
                V2FluxItem = new V2FluxItem { DirectXrayEgress = true }
            });

            var store = new PlanStore();
            var plan = new BridgePlan(10897, "u", "p", 10898, Convert.ToBase64String(new byte[16]), "proxy", "vless", "h", "eth0");
            var state = new PlanState { Plan = plan, ControllerPort = 19097, IsAdapted = true, ProfileId = "p-a" };
            store.Set("m-a", "p-a", state);
            store.MarkPrepared(state);
            store.TryPromote("p-a", 10897, out _);

            var detectCount = 0;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            using var watcher = new NetworkInterfaceWatcher(
                store,
                detectInterface: () =>
                {
                    var n = Interlocked.Increment(ref detectCount);
                    if (n == 1)
                    {
                        firstEntered.SetResult();
                        releaseFirst.Task.GetAwaiter().GetResult();
                    }
                    else
                    {
                        secondSeen.TrySetResult();
                    }
                    return "eth0";
                },
                getGeneration: () => 1,
                getProfile: _ => Task.FromResult<ProfileItem?>(null),
                buildAndLoad: (_, _) => Task.CompletedTask,
                debounceDelay: TimeSpan.FromMilliseconds(20));

            watcher.UpdateActiveState();
            watcher.TriggerChangeForTest();
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

            // Fire a second event while the first check is still running.
            watcher.TriggerChangeForTest();
            await Task.Delay(60);
            releaseFirst.SetResult();

            await secondSeen.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Assert.That(detectCount).IsGreaterThanOrEqualTo(2);
        }
        finally
        {
            ConfigState.Instance.SetCurrent(oldConfig);
        }
    }

    [Test]
    public async Task RuleSaveServiceInvokesRulesSavedOutsideGateAndIsolatesSubscriberErrors()
    {
        var reentered = false;
        var applies = 0;
        var service = new RuleSaveService(
            (_, _) => Task.FromResult(0),
            () => "rule",
            () =>
            {
                Interlocked.Increment(ref applies);
                return Task.FromResult(new RetResult(true, null, null));
            });

        service.RulesSaved += _unused =>
        {
            if (!reentered)
            {
                reentered = true;
                // Re-entering SaveAsync from RulesSaved must not deadlock.
                _ = service.SaveAsync("DOMAIN,re.example,DIRECT", false).GetAwaiter().GetResult();
            }
            throw new InvalidOperationException("broken subscriber");
        };

        var result = await service.SaveAsync("DOMAIN,first.example,DIRECT", false);
        await Assert.That(result.Outcome).IsEqualTo(RuleSaveOutcome.Applied);
        await Assert.That(reentered).IsTrue();
        await Assert.That(applies).IsEqualTo(2);
    }
}
