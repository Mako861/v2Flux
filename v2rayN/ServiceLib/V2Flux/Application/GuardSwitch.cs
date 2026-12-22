namespace ServiceLib.V2Flux.Application;

// The saved preference may already be OFF while the OS still has rules.
// In that state the next click must retry removal rather than enable protection.
internal readonly record struct GuardSwitch(bool On, string Text)
{
    internal static GuardSwitch Read(IV2FluxGuardHost host, bool hardConfigured)
    {
        if (host.IsHardKillSwitchArmed) return new(true, V2FluxText.KillSwitchHardArmed);
        if (host.GuardCleanupPending) return new(true, V2FluxText.KillSwitchCleanupPending);
        if (!host.KillSwitchEnabled) return new(false, V2FluxText.KillSwitchOff);
        return new(true, hardConfigured ? V2FluxText.KillSwitchHardOn : V2FluxText.KillSwitchSoftOn);
    }
}
