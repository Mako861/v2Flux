using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.V2Flux.Application;
using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Runtime;
using V2Flux.Core;
using V2Flux.Integration;

namespace V2Flux.Tests;

public class TunTransitionTests
{
    [Test]
    public async Task DeactivationSkipsStaleConfirmationAndPreservesCancellation()
    {
        var intent = new TunIntent(true);
        intent.TryRequest(false);
        var request = intent.Current;
        var calls = 0;
        var stale = await TunDeactivation.DisableAsync(intent, request, true, () =>
        {
            intent.TryRequest(true);
            intent.TryRequest(false);
            return Task.FromResult(true);
        }, () => { calls++; return Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected)); });
        await Assert.That(stale.Status).IsEqualTo(TunDeactivationStatus.Superseded);
        await Assert.That(calls).IsEqualTo(0);
        var cancelled = await TunDeactivation.DisableAsync(intent, intent.Current, true,
            () => Task.FromResult(false), () => throw new InvalidOperationException());
        await Assert.That(cancelled.Status).IsEqualTo(TunDeactivationStatus.Cancelled);
    }

    [Test]
    public async Task DeactivationReportsDisconnectOutcome()
    {
        var intent = new TunIntent(false);
        var failed = await TunDeactivation.DisableAsync(intent, intent.Current, false,
            () => throw new InvalidOperationException(), () => Task.FromResult(new ConnectionResult(ConnectionOutcome.StopFailed, Message: "error")));
        await Assert.That(failed.Status).IsEqualTo(TunDeactivationStatus.Failed);
        var success = await TunDeactivation.DisableAsync(intent, intent.Current, false,
            () => throw new InvalidOperationException(), () => Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected)));
        await Assert.That(success.Status).IsEqualTo(TunDeactivationStatus.Disconnected);
    }

    [Test]
    public async Task DeniedElevationRestoresSavedOffPosition()
    {
        var config = new Config { TunModeItem = new() };
        var writes = new List<bool>();
        var result = await TunActivation.EnableAsync(config, new TunIntent(true),
            () => Task.FromResult(TunActivationResult.Denied), () =>
            {
                writes.Add(config.TunModeItem.EnableTun);
                return Task.FromResult(0);
            });
        await Assert.That(result).IsEqualTo(TunActivationResult.Denied);
        await Assert.That(writes.SequenceEqual([true, false])).IsTrue();
    }

    [Test]
    public async Task OffWhileSavingOnSkipsElevationAndReload()
    {
        var config = new Config { TunModeItem = new() };
        var intent = new TunIntent(true);
        var result = await TunActivation.EnableAsync(config, intent,
            () => throw new InvalidOperationException("Obsolete privilege prompt"), () =>
            {
                intent.TryRequest(false);
                return Task.FromResult(0);
            });
        await Assert.That(result).IsEqualTo(TunActivationResult.Superseded);
    }

    [Test]
    public async Task ACompletedOldTransitionCannotRestoreOverNewerSwitchIntent()
    {
        var intent = new TunIntent(true);
        var profileRevision = intent.Current.Revision;
        await Assert.That(intent.TryRequest(false)).IsTrue();
        var off = intent.Current;
        await Assert.That(intent.TryRequest(true, profileRevision)).IsFalse();
        await Assert.That(intent.TryRequest(true)).IsTrue();
        var on = intent.Current;
        await Assert.That(intent.TryRestore(off, false)).IsFalse();
        await Assert.That(intent.Current).IsEqualTo(on);
        await Assert.That(intent.TryRequest(false)).IsTrue();
        await Assert.That(intent.TryRestore(on, true)).IsFalse();
        await Assert.That(intent.Current.Desired).IsFalse();
        var latest = intent.Current;
        await Assert.That(intent.TryRestore(latest, true)).IsTrue();
        await Assert.That(intent.Current.Desired).IsTrue();
    }

    [Test]
    public async Task ProfileActivationReloadsStableOnTunnelWithoutAnotherTunTransition()
    {
        var intent = new TunIntent(true);
        var revision = intent.Current.Revision;
        await Assert.That(intent.CanReloadExistingTunnel(true, false, revision)).IsTrue();
        await Assert.That(intent.CanReloadExistingTunnel(true, true, revision)).IsFalse();
        await Assert.That(intent.CanReloadExistingTunnel(false, false, revision)).IsFalse();

        await Assert.That(intent.TryRequest(false)).IsTrue();
        await Assert.That(intent.CanReloadExistingTunnel(true, false, revision)).IsFalse();
        await Assert.That(intent.CanReloadExistingTunnel(true, false, intent.Current.Revision)).IsFalse();
        await Assert.That(intent.TryRequest(true)).IsTrue();
        await Assert.That(intent.CanReloadExistingTunnel(true, false, revision)).IsFalse();
        await Assert.That(intent.CanReloadExistingTunnel(true, false, intent.Current.Revision)).IsTrue();
    }

    [Test]
    public async Task ReloadQueueCoalescesWithoutPublishingIdleBetweenJobs()
    {
        var queue = new ReloadCoordinator();
        var busy = new List<bool>();
        var startups = new List<bool>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Work(bool startup)
        {
            startups.Add(startup);
            if (startups.Count != 1) return;
            entered.SetResult();
            await release.Task;
        }
        var first = queue.RunAsync(true, Work, busy.Add);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await queue.RunAsync(false, Work, busy.Add);
            await queue.RunAsync(false, Work, busy.Add);
            await Assert.That(busy.SequenceEqual(new[] { true })).IsTrue();
        }
        finally { release.SetResult(); }
        await first;
        await Assert.That(startups.SequenceEqual(new[] { true, false })).IsTrue();
        await Assert.That(busy.SequenceEqual(new[] { true, false })).IsTrue();
    }

    [Test]
    public async Task SupersededWaiterLeavesQueueWithoutReleasingTheCurrentLoad()
    {
        var lifecycle = new CoreLifecycle();
        Task<CoreLifecycle.Load?> latest;
        using (var running = await lifecycle.BeginLoadAsync(0))
        {
            var queued = lifecycle.BeginLoadAsync(1);
            latest = lifecycle.BeginLoadAsync(2);
            await Assert.That(await queued.WaitAsync(TimeSpan.FromSeconds(3))).IsNull();
            await Assert.That(running!.Token.IsCancellationRequested).IsTrue();
            await Assert.That(latest.IsCompleted).IsFalse();
        }
        using var winner = await latest.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(winner!.Generation).IsEqualTo(3L);
        await Assert.That(winner.Token.IsCancellationRequested).IsFalse();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task LostControllerResponseRequiresConfirmedRollback(bool restoreFails)
    {
        var requests = new List<string>();
        var rules = new MihomoConfigSwitch("running", yaml =>
        {
            requests.Add(yaml);
            if (yaml == "candidate") throw new IOException("lost response after apply");
            return Task.FromResult(new RetResult(!restoreFails, null, null));
        });

        await Assert.That(await rules.RestoreAsync()).IsTrue();
        await Assert.That(requests).IsEmpty();
        try { await rules.ApplyAsync("candidate"); }
        catch (IOException) { /* The controller received the request. */ }
        await Assert.That(await rules.RestoreAsync()).IsEqualTo(!restoreFails);
        await Assert.That(requests.SequenceEqual(new[] { "candidate", "running" })).IsTrue();
    }

    [Test]
    public async Task StopIsQueuedBeforeTheNextLoad()
    {
        var lifecycle = new CoreLifecycle();
        Task stop;
        Task<CoreLifecycle.Load?> next;
        using (var running = await lifecycle.BeginLoadAsync(0))
        {
            stop = lifecycle.QueueStopAsync();
            next = lifecycle.BeginLoadAsync(2);
            await Assert.That(running!.Token.IsCancellationRequested).IsTrue();
        }
        await stop.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(lifecycle.IsTransitioning).IsTrue();
        await Assert.That(next.IsCompleted).IsFalse();
        lifecycle.FinishStop();
        using var load = await next.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.That(load!.Generation).IsEqualTo(3L);
    }

    [Test]
    public async Task TransitionSpansPublicationAndCleanup()
    {
        var lifecycle = new CoreLifecycle();
        await Assert.That(lifecycle.IsTransitioning).IsFalse();
        using (var load = await lifecycle.BeginLoadAsync(0))
        {
            var published = false;
            load!.Publish(() => published = true);
            await Assert.That(published).IsTrue();
            await Assert.That(lifecycle.IsTransitioning).IsTrue();
        }
        await Assert.That(lifecycle.IsTransitioning).IsFalse();
        await lifecycle.QueueStopAsync();
        await Assert.That(lifecycle.IsTransitioning).IsTrue();
        lifecycle.FinishStop();
        await Assert.That(lifecycle.IsTransitioning).IsFalse();
    }

    [Test]
    public async Task WatchdogRequiresFiveConsecutiveMissesForTheSamePair()
    {
        using var first = new TunWatchdog();
        using var replacement = new TunWatchdog();
        for (var i = 0; i < 4; i++) await Assert.That(first.Observe(false)).IsFalse();
        await Assert.That(replacement.Observe(false)).IsFalse();
        await Assert.That(first.Observe(true)).IsFalse();
        for (var i = 0; i < 4; i++) await Assert.That(first.Observe(false)).IsFalse();
        await Assert.That(first.Observe(false)).IsTrue();
        await Assert.That(first.Observe(false)).IsFalse();
    }

    [Test]
    public async Task PreparedLoadIsRejectedAfterOffInvalidatesItsGeneration()
    {
        var manager = new CoreManager();
        var generation = manager.LoadGeneration;
        manager.CancelPendingLoad();
        var latest = manager.LoadGeneration;
        await Assert.That(await manager.LoadCore(null, null, expectedGeneration: generation)).IsFalse();
        await Assert.That(manager.LoadGeneration).IsEqualTo(latest);
        await Assert.That(manager.IsCorePairAlive).IsFalse();
    }

    [Test]
    public async Task DiscardingOutdatedCandidateDoesNotDiscardNewPlanWithReusedPort()
    {
        var store = new PlanStore();
        var first = new PlanState { Plan = CreatePlan("first") };
        var second = new PlanState { Plan = CreatePlan("second") };
        store.Set("profile-a", "pre-a", first);
        store.MarkPrepared(first);
        store.Set("profile-b", "pre-b", second);
        store.DiscardCandidate("pre-a", first.Plan.BridgePort);
        await Assert.That(store.TryGet("pre-b", out var candidate)).IsTrue();
        await Assert.That(ReferenceEquals(candidate, second)).IsTrue();
        store.DiscardCandidate("pre-b", second.Plan.BridgePort);
        await Assert.That(store.TryGet("pre-b", out _)).IsFalse();
    }

    [Test]
    public async Task CoordinatorEnablesTunAndPublishesReloadOnce()
    {
        var config = new Config { TunModeItem = new() };
        var ui = false;
        var reloads = 0;
        var busy = new List<bool>();
        var coordinator = new TunTransitionCoordinator(
            config,
            initialDesired: false,
            setTunUi: v => ui = v,
            beginBusy: _ => busy.Add(true),
            updateBusy: _ => { },
            endBusy: () => busy.Add(false),
            publishReload: () => reloads++,
            notify: _ => { },
            confirmDisable: _ => Task.FromResult(true),
            requestPrivileges: () => Task.FromResult(TunActivationResult.Ready),
            disconnect: () => Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected)),
            isPairAlive: () => false,
            saveConfig: () => Task.FromResult(0),
            hasPrivileges: () => true,
            isWindows: () => true);

        var ok = await coordinator.SetDesiredAsync(true, coordinator.Revision);
        await Assert.That(ok).IsTrue();
        await Assert.That(config.TunModeItem.EnableTun).IsTrue();
        await Assert.That(ui).IsTrue();
        await Assert.That(reloads).IsEqualTo(1);
        await Assert.That(busy.SequenceEqual([true, false])).IsTrue();
    }

    [Test]
    public async Task CoordinatorCancelledDisableRestoresUiAndSchedulesReloadWhenDead()
    {
        var config = new Config { TunModeItem = new() { EnableTun = true }, V2FluxItem = new() { ConfirmTunDisable = true } };
        var ui = true;
        var reloads = 0;
        var coordinator = new TunTransitionCoordinator(
            config,
            initialDesired: true,
            setTunUi: v => ui = v,
            beginBusy: _ => { },
            updateBusy: _ => { },
            endBusy: () => { },
            publishReload: () => reloads++,
            notify: _ => { },
            confirmDisable: _ => Task.FromResult(false),
            requestPrivileges: () => Task.FromResult(TunActivationResult.Ready),
            disconnect: () => throw new InvalidOperationException("Must not disconnect when cancelled"),
            isPairAlive: () => false,
            saveConfig: () => Task.FromResult(0),
            hasPrivileges: () => true,
            isWindows: () => true);

        coordinator.RequestIntent(false);
        await coordinator.RunTransitionLoopAsync();
        await Assert.That(ui).IsTrue();
        await Assert.That(config.TunModeItem.EnableTun).IsTrue();
        await Assert.That(reloads).IsEqualTo(1);
    }

    [Test]
    public async Task CoordinatorDeniedPrivilegesRestoresOffWithoutReload()
    {
        var config = new Config { TunModeItem = new() { EnableTun = false } };
        var ui = false;
        var reloads = 0;
        var coordinator = new TunTransitionCoordinator(
            config,
            initialDesired: false,
            setTunUi: v => ui = v,
            beginBusy: _ => { },
            updateBusy: _ => { },
            endBusy: () => { },
            publishReload: () => reloads++,
            notify: _ => { },
            confirmDisable: _ => Task.FromResult(true),
            requestPrivileges: () => Task.FromResult(TunActivationResult.Denied),
            disconnect: () => Task.FromResult(new ConnectionResult(ConnectionOutcome.Disconnected)),
            isPairAlive: () => false,
            saveConfig: () => Task.FromResult(0),
            hasPrivileges: () => false,
            isWindows: () => true);

        var ok = await coordinator.SetDesiredAsync(true, coordinator.Revision);
        await Assert.That(ok).IsFalse();
        await Assert.That(config.TunModeItem.EnableTun).IsFalse();
        await Assert.That(ui).IsFalse();
        await Assert.That(reloads).IsEqualTo(0);
    }

    private static BridgePlan CreatePlan(string hash) => new(2080, "test-user", "test-password", 2081,
        Convert.ToBase64String(new byte[16]), "proxy", "vless", hash);
}
