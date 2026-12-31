using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Runtime;

namespace V2Flux.Tests;

public class CoreHealthTests
{
    [Test]
    [Arguments(true, true, true, true, true, "node", "node", ClientHealthState.Success)]
    [Arguments(true, true, true, false, false, "node", "node", ClientHealthState.Success)]
    [Arguments(true, false, true, true, true, "node", "node", ClientHealthState.Warning)]
    [Arguments(true, true, false, true, true, "node", "node", ClientHealthState.Warning)]
    [Arguments(true, true, true, true, false, "node", "node", ClientHealthState.Warning)]
    [Arguments(true, true, true, true, true, "node", "old", ClientHealthState.Warning)]
    [Arguments(true, true, true, true, true, "", "", ClientHealthState.Warning)]
    [Arguments(true, true, true, true, true, "node", null, ClientHealthState.Warning)]
    [Arguments(true, true, true, false, false, null, "node", ClientHealthState.Warning)]
    [Arguments(false, true, true, true, true, "node", "node", ClientHealthState.Info)]
    public async Task EvaluatesLocalVpnReadiness(bool tunEnabled, bool pairAlive, bool runningPairUsesTun,
        bool managed, bool tunInterfacePresent, string? selectedProfileId, string? runningProfileId,
        ClientHealthState expected)
    {
        var health = CoreHealth.Evaluate(new ConnectionSnapshot
        {
            DesiredTun = tunEnabled,
            PairAlive = pairAlive,
            UsesTun = runningPairUsesTun,
            Managed = managed,
            ControllerReady = true, BridgeReady = true,
            ActualTun = managed ? tunInterfacePresent : pairAlive && runningPairUsesTun,
            RequestedProfileId = selectedProfileId,
            RunningProfileId = runningProfileId
        }.WithStage(false));

        await Assert.That(health.State).IsEqualTo(expected);
    }

    [Test]
    [Arguments(true, "FAILED", ClientHealthState.Error)]
    [Arguments(false, "ERROR", ClientHealthState.Warning)]
    [Arguments(false, "Disarm failed", ClientHealthState.Warning)]
    [Arguments(false, "Recovery required", ClientHealthState.Warning)]
    [Arguments(false, null, ClientHealthState.Info)]
    public async Task GuardTakesPriorityOverTransition(bool hardGuardArmed, string? guardStatus, ClientHealthState expected)
    {
        var health = CoreHealth.Evaluate(new ConnectionSnapshot
        {
            HardGuardArmed = hardGuardArmed,
            GuardStatus = guardStatus,
            DesiredTun = true,
            PairAlive = true,
            UsesTun = true,
            Managed = true,
            ActualTun = true,
            ControllerReady = true,
            RequestedProfileId = "node",
            RunningProfileId = "node"
        }.WithStage(true));

        await Assert.That(health.State).IsEqualTo(expected);
    }
    [Test]
    [Arguments(true, false, ClientHealthState.Warning)]
    [Arguments(true, true, ClientHealthState.Success)]
    [Arguments(false, false, ClientHealthState.Success)]
    public async Task EvaluatesControllerReadiness(bool managed, bool controllerReady, ClientHealthState expected)
    {
        var snapshot = new ConnectionSnapshot
        {
            DesiredTun = true, ActualTun = true, PairAlive = true, UsesTun = true,
            Managed = managed, ControllerReady = controllerReady, BridgeReady = true,
            RequestedProfileId = "node", RunningProfileId = "node"
        }.WithStage(false);

        await Assert.That(CoreHealth.Evaluate(snapshot).State).IsEqualTo(expected);
    }
    [Test]
    [Arguments(true, false, false, null, false, ClientHealthState.Warning)]
    [Arguments(false, false, false, null, true, ClientHealthState.Success)]
    [Arguments(true, true, true, null, false, ClientHealthState.Error)]
    [Arguments(true, true, false, "recovery required", false, ClientHealthState.Warning)]
    public async Task ReadinessIncludesBridgeAndGuard(bool managed, bool bridgeReady, bool hardGuard,
        string? guardStatus, bool ready, ClientHealthState health)
    {
        var snapshot = new ConnectionSnapshot
        {
            DesiredTun = true, ActualTun = true, PairAlive = true, UsesTun = true,
            Managed = managed, ControllerReady = true, BridgeReady = bridgeReady,
            HardGuardArmed = hardGuard, GuardStatus = guardStatus,
            RequestedProfileId = "node", RunningProfileId = "node"
        }.WithStage(false);
        await Assert.That(snapshot.Stage == ConnectionStage.Ready).IsEqualTo(ready);
        await Assert.That(CoreHealth.Evaluate(snapshot).State).IsEqualTo(health);
    }

    [Test]
    public async Task UnconfirmedStopCannotShowOff()
    {
        var state = new ConnectionSnapshot { LastError = "stop-failed" }.WithStage(false);
        await Assert.That(state.Stage).IsEqualTo(ConnectionStage.Failed);
        await Assert.That(CoreHealth.Evaluate(state).State).IsEqualTo(ClientHealthState.Warning);
    }

    [Test]
    [Arguments("tun-lost", "TUN")]
    [Arguments("core-exit", "Ядро")]
    [Arguments("privileges-denied", "прав")]
    [Arguments("validation-failed", "проверку")]
    [Arguments("missing-profile", "Профиль")]
    [Arguments("stop-failed", "остановить")]
    public async Task ExplainsKnownErrors(string error, string explanation)
    {
        var snapshot = new ConnectionSnapshot { DesiredTun = true, LastError = error }.WithStage(false);
        await Assert.That(CoreHealth.Evaluate(snapshot).Tooltip.Contains(explanation)).IsTrue();
    }

    [Test]
    [Arguments("core-exit", ClientHealthState.Error, "⛔ Ядро остановлено – трафик напрямую")]
    [Arguments("tun-lost", ClientHealthState.Error, "⛔ Туннель потерян – трафик напрямую")]
    [Arguments("privileges-denied", ClientHealthState.Warning, "⚠️ Нужны права администратора")]
    [Arguments("validation-failed", ClientHealthState.Warning, "⚠️ Ошибка конфигурации")]
    public async Task PostCrashAndDisarmErrorsUseSpecificTitles(string error, ClientHealthState expectedState, string expectedTitle)
    {
        var snapshot = new ConnectionSnapshot { DesiredTun = true, HardGuardArmed = false, LastError = error }.WithStage(false);
        var status = CoreHealth.Evaluate(snapshot);
        await Assert.That(status.State).IsEqualTo(expectedState);
        await Assert.That(status.Text).IsEqualTo(expectedTitle);
    }

    [Test]
    public async Task HealthyTransitionGuardShowsInfoDuringSwitchAndErrorAfter()
    {
        var baseSnapshot = new ConnectionSnapshot
        {
            HardGuardArmed = true,
            GuardStatus = "windows/wfp: armed",
            DesiredTun = true,
            PairAlive = true,
            UsesTun = true,
            Managed = true,
            ActualTun = true,
            ControllerReady = true,
            BridgeReady = true,
            RequestedProfileId = "node",
            RunningProfileId = "node"
        };

        var switching = CoreHealth.Evaluate(baseSnapshot.WithStage(true));
        await Assert.That(switching.State).IsEqualTo(ClientHealthState.Info);
        await Assert.That(switching.Text).Contains("Kill Switch");

        var settled = CoreHealth.Evaluate(baseSnapshot.WithStage(false));
        await Assert.That(settled.State).IsEqualTo(ClientHealthState.Error);
    }
}
