using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using ServiceLib.Services;
using ServiceLib.V2Flux.Application;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class ConnectionStateTests
{
    [Test]
    public async Task WindowsCleanupAddressesTheExistingV2FluxAdapter()
    {
        await Assert.That(V2FluxTunCleanup.DeviceId(V2FluxConstants.TunDeviceName))
            .IsEqualTo(@"SWD\Wintun\{c54ee1f3-0496-0a3b-3865-19d20ab4d0df}");
    }

    [Test]
    public async Task WindowsCleanupIncludesPlainAndWintunPrefixedDeviceIds()
    {
        var ids = V2FluxTunCleanup.DeviceIds(V2FluxConstants.TunDeviceName);
        var expectedPlain = V2FluxTunCleanup.DeviceId(V2FluxConstants.TunDeviceName);
        var expectedPrefixed = V2FluxTunCleanup.DeviceId("wintun" + V2FluxConstants.TunDeviceName);
        await Assert.That(ids).Count().IsEqualTo(2);
        await Assert.That(ids).Contains(expectedPlain);
        await Assert.That(ids).Contains(expectedPrefixed);
    }

    [Test]
    public async Task PortScanRunsEveryTenthTickOrImmediatelyAfterChange()
    {
        using var monitor = new TunWatchdog();
        for (var tick = 1; tick <= 20; tick++)
            await Assert.That(monitor.PortCheckDue(false)).IsEqualTo(tick % 10 == 0);
        monitor.RequestPortCheck();
        await Assert.That(monitor.PortCheckDue(false)).IsTrue();
        await Assert.That(monitor.PortCheckDue(false)).IsFalse();
        await Assert.That(monitor.PortCheckDue(true)).IsTrue();
        await Assert.That(monitor.PortCheckDue(false)).IsFalse();
    }

    [Test]
    public async Task LocalListenersReflectLossAndRecoveryIndependently()
    {
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        using var bridge = new TcpListener(IPAddress.Loopback, 0);
        controller.Start();
        bridge.Start();
        var controllerPort = ((IPEndPoint)controller.LocalEndpoint).Port;
        var bridgePort = ((IPEndPoint)bridge.LocalEndpoint).Port;
        LocalReadiness Read() => LocalReadiness.Check(bridgePort, controllerPort,
            IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners());

        await Assert.That(Read()).IsEqualTo(new LocalReadiness(true, true));
        bridge.Stop();
        await Assert.That(Read()).IsEqualTo(new LocalReadiness(false, true));
        using var replacement = new TcpListener(IPAddress.Loopback, bridgePort);
        replacement.Start();
        controller.Stop();
        await Assert.That(Read()).IsEqualTo(new LocalReadiness(true, false));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task FailedStopRetainsOnlyTheUnconfirmedHandle(bool throws)
    {
        using var main = new ProcessService("unused", "", ".", false, false, null, null);
        using var pre = new ProcessService("unused", "", ".", false, false, null, null);
        int attempts = 0, preStops = 0;
        var stopper = new CoreProcessStopper(process =>
        {
            if (ReferenceEquals(process, pre))
            {
                preStops++;
                return Task.FromResult(true);
            }
            if (++attempts == 1 && throws) throw new InvalidOperationException("test stop failure");
            return Task.FromResult(attempts > 1);
        });
        await Assert.That(await stopper.StopPairAsync(main, pre)).IsFalse();
        await Assert.That(stopper.HasPending).IsTrue();
        await Assert.That(await stopper.StopPairAsync(null, null)).IsTrue();
        await Assert.That(attempts).IsEqualTo(2);
        await Assert.That(preStops).IsEqualTo(1);
    }

    [Test]
    public async Task StopPairDeduplicatesPendingMainAndPreHandles()
    {
        using var main = new ProcessService("unused", "", ".", false, false, null, null);
        using var pre = new ProcessService("unused", "", ".", false, false, null, null);
        var mainCalls = 0;
        var preCalls = 0;
        var pass = 0;
        var stopper = new CoreProcessStopper(process =>
        {
            if (ReferenceEquals(process, main))
            {
                Interlocked.Increment(ref mainCalls);
                return Task.FromResult(pass >= 2);
            }
            Interlocked.Increment(ref preCalls);
            return Task.FromResult(pass >= 2);
        });
        pass = 1;
        await Assert.That(await stopper.StopPairAsync(main, pre)).IsFalse();
        pass = 2;
        // Passing the same handles again while they are already in _pending must call StopAsync once each.
        await Assert.That(await stopper.StopPairAsync(main, pre)).IsTrue();
        await Assert.That(mainCalls).IsEqualTo(2);
        await Assert.That(preCalls).IsEqualTo(2);
    }

    [Test]
    public async Task ReusedPreCoreIgnoresDetachedHandlerAndReportsOneFailurePerPair()
    {
        static ProcessService Idle() => new("unused", "", ".", false, false, null, null);
        using var first = Idle();
        using var second = Idle();
        using var pre = Idle();
        var reports = new List<CoreExitSubscription>();
        using var old = new CoreExitSubscription(first, pre, (_, source) => reports.Add(source));
        Action<ProcessService> delayed = old.Report;
        old.Dispose();
        using var current = new CoreExitSubscription(second, pre, (_, source) => reports.Add(source));
        delayed(pre);
        current.Report(first);
        await Assert.That(reports.Count).IsEqualTo(0);
        current.Report(pre);
        current.Report(second);
        await Assert.That(reports.Count).IsEqualTo(1);
        await Assert.That(reports[0] == current).IsTrue();
    }

    [Test]
    public async Task SpeedtestIsBoundToLatestProbeAndConnection()
    {
        var history = new AvailabilityHistory();
        var old = history.Begin();
        var latest = history.Begin();
        var sample = new AvailabilitySample("node", 4, DateTimeOffset.UtcNow, new(80, "192.0.2.1"));
        await Assert.That(history.TryRecord(old, sample, 4)).IsFalse();
        await Assert.That(history.TryRecord(latest, sample, 5)).IsFalse();
        await Assert.That(history.TryRecord(latest, sample, 4)).IsTrue();
        await Assert.That(history.ForProfile("other", 4)).IsNull();
        await Assert.That(history.ForProfile("node", 5)).IsNull();
        await Assert.That(history.ForProfile("node", 4)).IsEqualTo(sample);
    }

    [Test]
    public async Task CancelledWaiterCannotEnterOrKeepTheGate()
    {
        var lifecycle = new CoreLifecycle();
        for (var i = 0; i < 200; i++)
        {
            await lifecycle.Gate.WaitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            var queued = lifecycle.BeginLoadAsync(null);
            lifecycle.CancelPendingLoad();
            lifecycle.Gate.Release();
            using var cancelled = await queued.WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.That(cancelled).IsNull();
        }
        await Assert.That(lifecycle.IsTransitioning).IsFalse();
        await Assert.That(lifecycle.Gate.CurrentCount).IsEqualTo(1);
    }

    [Test]
    public async Task LastLoadGenerationTracksOnlyAcceptedLoads()
    {
        var lifecycle = new CoreLifecycle();
        var first = await lifecycle.BeginLoadAsync(null);
        await Assert.That(first).IsNotNull();
        var accepted = first!.Generation;
        await Assert.That(lifecycle.LastLoadGeneration).IsEqualTo(accepted);
        var queued = lifecycle.BeginLoadAsync(accepted);
        lifecycle.CancelPendingLoad();
        first.Dispose();
        using var cancelled = await queued;
        await Assert.That(cancelled).IsNull();
        await Assert.That(lifecycle.LastLoadGeneration).IsEqualTo(accepted);
        await Assert.That(lifecycle.Generation).IsGreaterThan(accepted);
    }

    [Test]
    public async Task ApplyRoutingHandlesUnchangedSaveFailureAndHotReload()
    {
        var config = new ServiceLib.Models.Configs.Config { V2FluxItem = new() { RoutingMode = "rule" } };
        var host = new StubHost { ClashControllerPort = 9090, ClashControllerSecret = "tok" };
        var saveResult = 0;
        var closedUrls = new List<string>();
        var service = new ConnectionService(
            new ServiceLib.Manager.CoreManager(),
            () => config,
            () => host,
            () => Task.FromResult(saveResult),
            (url, _) =>
            {
                closedUrls.Add(url);
                return Task.CompletedTask;
            });

        await Assert.That((await service.ApplyRoutingAsync("rule")).Outcome).IsEqualTo(ConnectionOutcome.Unchanged);
        await Assert.That(closedUrls).IsEmpty();

        saveResult = 1;
        await Assert.That((await service.ApplyRoutingAsync("global")).Outcome).IsEqualTo(ConnectionOutcome.SaveFailed);
        await Assert.That(config.V2FluxItem.RoutingMode).IsEqualTo("rule");
        await Assert.That(closedUrls).IsEmpty();

        saveResult = 0;
        host.HotReloadResult = new(true, null, null);
        await Assert.That((await service.ApplyRoutingAsync("global")).Outcome).IsEqualTo(ConnectionOutcome.Applied);
        await Assert.That(closedUrls.Count).IsEqualTo(1);
        await Assert.That(closedUrls[0]).IsEqualTo("http://127.0.0.1:9090");

        host.HotReloadResult = new(false, "tun changed", null);
        await Assert.That((await service.ApplyRoutingAsync("rule")).Outcome).IsEqualTo(ConnectionOutcome.ReloadRequired);
        await Assert.That(closedUrls.Count).IsEqualTo(1);
    }

    [Test]
    public async Task DisconnectRestoresTunWhenDisarmFails()
    {
        var config = new ServiceLib.Models.Configs.Config { TunModeItem = new() { EnableTun = true } };
        var host = new StubHost { DisarmResult = new(false, "wfp busy", null) };
        var service = new ConnectionService(new ServiceLib.Manager.CoreManager(), () => config, () => host, () => Task.FromResult(0));

        var result = await service.DisconnectAsync();
        await Assert.That(result.Outcome).IsEqualTo(ConnectionOutcome.DisarmFailed);
        await Assert.That(config.TunModeItem.EnableTun).IsTrue();
        await Assert.That(result.Message!).Contains("wfp busy");
    }

    private sealed class StubHost : IV2FluxHost
    {
        public ServiceLib.Models.Dto.RetResult HotReloadResult { get; set; } = new(false, null, null);
        public ServiceLib.Models.Dto.RetResult DisarmResult { get; set; } = new(true, null, null);
        public bool IsEnabled => true;
        public bool KillSwitchEnabled => false;
        public string? ClashControllerSecret { get; set; }
        public int? ClashControllerPort { get; set; }
        public int? RunningBridgePort => null;
        public int? RunningProtectPort => null;
        public bool IsTunOnlyMode => true;
        public bool CanStartTun => true;
        public bool IsHardKillSwitchArmed => false;
        public string? EgressGuardStatus => null;
        public string DisplayVersion => "0.1.4";
        public string UpdateVersion => "0.1.4";
        public Task OnCoreStartedAsync(ServiceLib.Models.CoreConfigs.CoreConfigContext? managedPreContext) => Task.CompletedTask;
        public Task OnCoreStoppedAsync() => Task.CompletedTask;
        public Task OnCoreFailedAsync(string reason) => Task.CompletedTask;
        public Task<ServiceLib.Models.Dto.RetResult> SetKillSwitchAsync(bool enabled) => Task.FromResult(new ServiceLib.Models.Dto.RetResult(true, null, null));
        public Task<ServiceLib.Models.Dto.RetResult> ExportDiagnosticLogAsync() => Task.FromResult(new ServiceLib.Models.Dto.RetResult(true, null, null));
        public bool IsV2Flux(ServiceLib.Models.Entities.ProfileItem node) => false;
        public Task<SubscriptionMode?> AskSubscriptionModeAsync(IReadOnlyList<string> urls) => Task.FromResult<SubscriptionMode?>(null);
        public ServiceLib.Models.Entities.ProfileItem? CreateTunPreCore(ServiceLib.Models.Entities.ProfileItem node, ServiceLib.Models.Configs.Config config) => null;
        public ServiceLib.Models.Dto.RetResult GenerateAdaptedXrayConfig(ServiceLib.Models.Entities.ProfileItem node, string fileName) => new(false, null, null);
        public ServiceLib.Models.Dto.RetResult GenerateMihomoConfig(ServiceLib.Models.CoreConfigs.CoreConfigContext preContext, string fileName) => new(false, null, null);
        public string? BuildPreviewMihomoConfig(string? userRulesText) => null;
        public string? BuildPreviewMihomoConfig(ServiceLib.Models.Entities.ProfileItem node, string? userRulesText = null, string? globalRulesText = null) => null;
        public LoadedCoreConfig? GetLoadedMihomoConfig() => null;
        public LoadedCoreConfig? GetLoadedXrayConfig() => null;
        public string? GetRunningMihomoYaml() => null;
        public void OnHotSwitchRolledBack() { }
        public Task<bool> SetFindProcessModeAsync(string mode) => Task.FromResult(false);
        public bool IsCandidateRedundant(ServiceLib.Models.Entities.ProfileItem preNode) => false;
        public void DiscardCandidate(ServiceLib.Models.Entities.ProfileItem preNode) { }
        public bool IsRunningTunCompatible(ServiceLib.Models.CoreConfigs.CoreConfigContext? preContext) => false;
        public Task ShowErrorAsync(string message) => Task.CompletedTask;
        public Task<ServiceLib.Models.Dto.RetResult> TryHotReloadConfigAsync() => Task.FromResult(HotReloadResult);
        public Task<ServiceLib.Models.Dto.RetResult> DisarmHardKillSwitchAsync() => Task.FromResult(DisarmResult);
        public Task<ServiceLib.Models.Dto.RetResult> ArmTransitionGuardAsync() => Task.FromResult(new ServiceLib.Models.Dto.RetResult(true, null, null));
        public Task RecoverEgressGuardAsync() => Task.CompletedTask;
        public Task OnAppClosingAsync() => Task.CompletedTask;
    }

    [Test]
    public async Task StopRetainsSelectedProfileWithoutShowingFailure()
    {
        var state = new ConnectionSnapshot { RequestedProfileId = "selected" };
        await Assert.That(state.WithStage(true, stopping: true).Stage).IsEqualTo(ConnectionStage.Disconnecting);
        await Assert.That(state.WithStage(false).Stage).IsEqualTo(ConnectionStage.Disconnected);
        await Assert.That((state with { DesiredTun = true }).WithStage(true).Stage).IsEqualTo(ConnectionStage.Connecting);
    }

    [Test]
    public async Task RejectedReloadCannotShowReadyForSameProfile()
    {
        var state = new ConnectionSnapshot
        {
            RequestedProfileId = "node", RunningProfileId = "node", DesiredTun = true,
            PairAlive = true, ActualTun = true, UsesTun = true, LastError = "start-failed"
        };
        await Assert.That(state.WithStage(true).Stage).IsEqualTo(ConnectionStage.Switching);
        await Assert.That(state.WithStage(false).Stage).IsEqualTo(ConnectionStage.Failed);
        await Assert.That(CoreHealth.Evaluate(state.WithStage(false)).State).IsEqualTo(ClientHealthState.Warning);
    }

    [Test]
    public async Task ShouldProbeAfterReloadOnlyOnStartOrProfileSwitch()
    {
        var cold = new ConnectionSnapshot { PairAlive = false, UsesTun = false, RunningProfileId = null };
        var noTun = new ConnectionSnapshot { PairAlive = true, UsesTun = false, RunningProfileId = "p1" };
        var runningP1 = new ConnectionSnapshot { PairAlive = true, UsesTun = true, RunningProfileId = "p1" };

        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(cold, "p1")).IsTrue();
        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(noTun, "p1")).IsTrue();
        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(runningP1, "p2")).IsTrue();
        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(runningP1, "p1")).IsFalse();
        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(cold, null)).IsFalse();
        await Assert.That(ServiceLib.ViewModels.MainWindowViewModel.ShouldProbeAfterReload(cold, "")).IsFalse();
    }
}
