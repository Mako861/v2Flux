#nullable enable
namespace ServiceLib.V2Flux.Runtime;

internal enum ConnectionStage
{
    Disconnected,
    Connecting,
    Switching,
    Disconnecting,
    Ready,
    Failed
}

internal sealed record ConnectionSnapshot
{
    public string? RequestedProfileId { get; init; }
    public string? RunningProfileId { get; init; }
    public string? GuardStatus { get; init; }
    public string? LastError { get; init; }
    public bool DesiredTun { get; init; }
    public bool ActualTun { get; init; }
    public bool PairAlive { get; init; }
    public bool UsesTun { get; init; }
    public bool Managed { get; init; }
    public bool ControllerReady { get; init; }
    public bool BridgeReady { get; init; }
    public bool HardGuardArmed { get; init; }
    public bool GuardProblem => GuardStatus != null
        && (GuardStatus.Contains("error", StringComparison.OrdinalIgnoreCase)
            || GuardStatus.Contains("disarm", StringComparison.OrdinalIgnoreCase)
            || GuardStatus.Contains("recovery", StringComparison.OrdinalIgnoreCase)
            || GuardStatus.Contains("failed", StringComparison.OrdinalIgnoreCase));
    public long Generation { get; init; }
    public ConnectionStage Stage { get; init; }

    public ConnectionSnapshot WithStage(bool transitioning, bool stopping = false)
    {
        if (transitioning)
        {
            var stage = stopping || string.IsNullOrWhiteSpace(RequestedProfileId)
                ? ConnectionStage.Disconnecting
                : PairAlive ? ConnectionStage.Switching : ConnectionStage.Connecting;
            return this with { Stage = stage };
        }
        if (!string.IsNullOrWhiteSpace(LastError))
        {
            return this with { Stage = ConnectionStage.Failed };
        }
        if (!PairAlive)
        {
            return this with { Stage = !DesiredTun || string.IsNullOrWhiteSpace(RequestedProfileId)
                ? ConnectionStage.Disconnected : ConnectionStage.Failed };
        }
        var ready = !string.IsNullOrWhiteSpace(RequestedProfileId)
            && RunningProfileId == RequestedProfileId
            && (!Managed || (ControllerReady && BridgeReady))
            && !HardGuardArmed && !GuardProblem
            && DesiredTun == UsesTun
            && DesiredTun == ActualTun;
        return this with { Stage = ready ? ConnectionStage.Ready : ConnectionStage.Failed };
    }
}
