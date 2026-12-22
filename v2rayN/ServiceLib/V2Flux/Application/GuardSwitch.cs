namespace ServiceLib.V2Flux.Application;

// The saved preference may already be OFF while the OS still has rules.
// In that state the next click must retry removal rather than enable protection.
internal readonly record struct GuardSwitch(bool On, string Text)
{
    internal static GuardSwitch Read(IV2FluxGuardHost host, bool hardConfigured)
    {
        if (host.IsHardKillSwitchArmed) return new(true, "Kill Switch: ON (hard, блокирует)");
        if (host.GuardCleanupPending) return new(true, "Kill Switch: снятие не подтверждено");
        if (!host.KillSwitchEnabled) return new(false, "Kill Switch: OFF");
        return new(true, hardConfigured ? "Kill Switch: ON (hard)" : "Kill Switch: ON (soft)");
    }
}
