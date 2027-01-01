#nullable enable
using ServiceLib.V2Flux.Runtime;

namespace ServiceLib.V2Flux.Application;

internal enum ConnectionOutcome
{
    Started, Disconnected, Applied, Unchanged, ReloadRequired,
    Superseded, TunDisabled, Restarting, MissingProfile, PrivilegesDenied,
    ValidationFailed, StartFailed, SaveFailed, DisarmFailed, StopFailed
}

internal readonly record struct ConnectionResult(ConnectionOutcome Outcome,
    string? ProfileId = null, long? Generation = null, string? Message = null);

public sealed class ConnectionService(
    CoreManager manager,
    Func<Config>? getConfig = null,
    Func<IV2FluxHost>? getHost = null,
    Func<Task<int>>? saveConfig = null,
    Func<string, string?, Task>? closeAllConnections = null)
{
    public static ConnectionService Instance { get; } = new(CoreManager.Instance);
    private readonly Func<Config> _getConfig = getConfig ?? (() => ConfigTextHandler.Config);
    private readonly Func<IV2FluxHost> _getHost = getHost ?? (() => V2FluxHost.Current);
    private readonly Func<Task<int>> _saveConfig = saveConfig ?? ConfigTextHandler.SaveConfig;
    private readonly Func<string, string?, Task> _closeAllConnections = closeAllConnections ?? (static (url, secret) =>
        ClashApiManager.CloseConnectionAtAsync(url, secret, null, TimeSpan.FromSeconds(2)));
    public bool IsManagedCoreRunning => manager.IsManagedCoreRunning;
    public Task InitAsync(Config config, Func<bool, string, Task> updateFunc) => manager.Init(config, updateFunc);
    internal Task<bool> StopCoreAsync() => manager.StopAndConfirmAsync();
    internal IObservable<RxVoid> Changed => manager.RuntimeChanged.AsObservable();
    internal AvailabilityHistory Availability { get; } = new();
    internal long Generation => manager.LoadGeneration;

    internal ConnectionSnapshot GetSnapshot(bool? desiredTun = null, bool busy = false)
    {
        var config = _getConfig();
        var host = _getHost();
        var generation = Generation;
        var managed = manager.IsManagedCoreRunning;
        var alive = manager.IsCorePairAlive;
        var usesTun = manager.RunningPairUsesTun;
        var ports = manager.ManagedPorts;
        var state = new ConnectionSnapshot
        {
            Generation = generation,
            RequestedProfileId = config.IndexId,
            RunningProfileId = manager.RunningProfileId,
            DesiredTun = desiredTun ?? config.TunModeItem.EnableTun,
            PairAlive = alive,
            UsesTun = usesTun,
            ActualTun = alive && usesTun && (!managed || manager.IsTunInterfacePresent),
            Managed = managed,
            ControllerReady = managed && alive && ports?.Controller == true && host.ClashControllerPort is > 0,
            BridgeReady = managed && alive && ports?.Bridge == true && host.RunningBridgePort is > 0,
            HardGuardArmed = host.IsHardKillSwitchArmed,
            GuardStatus = host.EgressGuardStatus,
            LastError = manager.LastError
        };
        return state.WithStage(busy || manager.IsTransitioning || generation != Generation, manager.IsStopping);
    }

    internal bool IsCurrent(string? id, long generation)
        => id != null && id == _getConfig().IndexId && id == manager.RunningProfileId &&
           manager.IsCorePairAlive && generation == Generation;

    internal bool CanProbe(ProfileItem profile, long generation)
        => generation == Generation && _getConfig().IndexId == profile.IndexId &&
           (!ManagedProfilePolicy.IsManagedProfile(profile) ||
            (IsCurrent(profile.IndexId, generation) && GetSnapshot().Stage == ConnectionStage.Ready));

    internal async Task<ConnectionResult> ConnectOrSwitchAsync(string? profileId, bool startup,
        Func<Task<TunActivationResult>> requestPrivileges, Action<NodeValidatorResult> notify)
    {
        var config = _getConfig();
        var generation = Generation;
        var desired = config.TunModeItem.EnableTun;
        bool Current() => generation == Generation && ReferenceEquals(config, _getConfig())
            && config.IndexId == profileId && config.TunModeItem.EnableTun == desired;

        if (!Current())
        {
            return new(ConnectionOutcome.Superseded);
        }
        // GetDefaultServer also selects a fallback if the selected profile was deleted.
        var profile = await ConfigTextHandler.GetDefaultServer();
        if (profile is not null) profileId = profile.IndexId;
        if (!Current())
        {
            return new(ConnectionOutcome.Superseded);
        }
        if (profile is null)
        {
            if (desired) manager.ReportPreparationFailure(generation, "missing-profile");
            return new(ConnectionOutcome.MissingProfile);
        }
        if (TunStartupPolicy.ShouldBlockReload(desired, ManagedProfilePolicy.IsManagedProfile(profile), startup))
        {
            return new(ConnectionOutcome.TunDisabled);
        }
        if (startup)
        {
            var privileges = await requestPrivileges();
            if (!Current())
            {
                return new(ConnectionOutcome.Superseded);
            }
            if (privileges == TunActivationResult.Denied)
            {
                manager.ReportPreparationFailure(generation, "privileges-denied");
                return new(ConnectionOutcome.PrivilegesDenied);
            }
            if (privileges == TunActivationResult.Restarting)
            {
                return new(ConnectionOutcome.Restarting);
            }
            if (privileges != TunActivationResult.Ready)
            {
                return new(ConnectionOutcome.Superseded);
            }
        }
        return await StartAsync(config, profile, generation, desired, notify);
    }

    private async Task<ConnectionResult> StartAsync(Config config, ProfileItem profileItem, long generation,
        bool desiredTun, Action<NodeValidatorResult> notify)
    {
        ProfileItem? candidate = null;
        try
        {
            bool IsCurrentRequest() => ReferenceEquals(config, _getConfig()) && config.IndexId == profileItem.IndexId && config.TunModeItem.EnableTun == desiredTun;

            long startedGeneration = 0;
            var coreStarted = false;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var previousCandidate = candidate;
                var allResult = await CoreConfigContextBuilder.BuildAll(config, profileItem);
                candidate = allResult.PreSocksResult?.Context.Node;
                if (previousCandidate is not null) _getHost().DiscardCandidate(previousCandidate);
                if (!IsCurrentRequest() || manager.LoadGeneration != generation)
                {
                    return new(ConnectionOutcome.Superseded);
                }
                notify(allResult.CombinedValidatorResult);
                if (!allResult.Success)
                {
                    manager.ReportPreparationFailure(generation, "validation-failed");
                    return new(ConnectionOutcome.ValidationFailed);
                }

                var allowPortRetry = attempt == 0;
                var initialGeneration = generation;
                coreStarted = await Task.Run(async () =>
                {
                    if (!IsCurrentRequest())
                    {
                        return false;
                    }
                    var ok = await manager.LoadCore(allResult.MainResult.Context,
                        allResult.PreSocksResult?.Context, allowHotSwitch: true, showHotSwitchError: false,
                        expectedGeneration: initialGeneration, allowPortRetry: allowPortRetry, requestedProfileId: profileItem.IndexId);
                    startedGeneration = manager.LastLoadGeneration;
                    if (!ok && manager.LastLoadHotSwitchFailed && IsCurrentRequest()
                        && startedGeneration > initialGeneration && manager.LoadGeneration == startedGeneration)
                    {
                        Logging.SaveLog("Reload: hot-switch failed; retrying as full reload to apply the requested profile");
                        var fallbackExpected = startedGeneration;
                        ok = await manager.LoadCore(allResult.MainResult.Context,
                            allResult.PreSocksResult?.Context, allowHotSwitch: false, showHotSwitchError: true,
                            expectedGeneration: fallbackExpected, requestedProfileId: profileItem.IndexId);
                        startedGeneration = manager.LastLoadGeneration;
                        if (startedGeneration <= fallbackExpected)
                        {
                            return false;
                        }
                    }
                    if (!ok || !IsCurrentRequest() || startedGeneration <= initialGeneration
                        || manager.LoadGeneration != startedGeneration) return false;
                    // For managed TUN-only starts, V2FluxHostImpl.AfterCoreStartedAsync already clears sysproxy.
                    var alreadyClearedManaged = allResult.PreSocksResult?.Context is not null
                        && V2FluxHost.Current.IsTunOnlyMode
                        && config.SystemProxyItem?.SysProxyType == ESysProxyType.ForcedClear;
                    if (!alreadyClearedManaged)
                    {
                        await SysProxyHandler.UpdateSysProxy(config, false);
                    }
                    return IsCurrentRequest() && manager.LoadGeneration == startedGeneration;
                });
                if (coreStarted || !allowPortRetry || !manager.LastLoadCandidatePortBusy ||
                    !IsCurrentRequest() || startedGeneration <= initialGeneration
                    || manager.LoadGeneration != startedGeneration) break;

                Logging.SaveLog("Reload: candidate bridge port became unavailable; preparing another candidate");
                generation = startedGeneration;
            }
            if (!IsCurrentRequest() || Generation != startedGeneration)
            {
                return new(ConnectionOutcome.Superseded);
            }
            return coreStarted ? new(ConnectionOutcome.Started, profileItem.IndexId, startedGeneration)
                : new(ConnectionOutcome.StartFailed);
        }
        finally
        {
            if (candidate is not null) _getHost().DiscardCandidate(candidate);
        }
    }

    internal async Task<ConnectionResult> ApplyRoutingAsync(string mode)
    {
        var config = _getConfig();
        config.V2FluxItem ??= new();
        var previous = config.V2FluxItem.RoutingMode;
        if (string.Equals(previous, mode, StringComparison.OrdinalIgnoreCase))
        {
            return new(ConnectionOutcome.Unchanged);
        }
        config.V2FluxItem.RoutingMode = mode;
        if (await _saveConfig() != 0)
        {
            config.V2FluxItem.RoutingMode = previous;
            return new(ConnectionOutcome.SaveFailed);
        }
        var host = _getHost();
        var result = await host.TryHotReloadConfigAsync();
        if (result.Success && host.ClashControllerPort is int port && port > 0)
        {
            try
            {
                await _closeAllConnections($"http://127.0.0.1:{port}", host.ClashControllerSecret);
            }
            catch (Exception ex)
            {
                Logging.SaveLog("ConnectionService.CloseConnectionsAfterRoutingSwitch", ex);
            }
        }
        return new(result.Success ? ConnectionOutcome.Applied : ConnectionOutcome.ReloadRequired);
    }

    public static Task<bool> SetProcessLookupActiveAsync(bool active)
        => V2FluxHost.Plan.SetFindProcessModeAsync(active ? "always" : "strict");

    internal async Task<ConnectionResult> DisconnectAsync()
    {
        var config = _getConfig();
        var previous = config.TunModeItem.EnableTun;
        config.TunModeItem.EnableTun = false;
        if (await _saveConfig() != 0)
        {
            config.TunModeItem.EnableTun = previous;
            return new(ConnectionOutcome.SaveFailed, Message: "Не удалось сохранить настройку TUN.");
        }

        manager.CancelPendingLoad();
        var disarm = await _getHost().DisarmHardKillSwitchAsync();
        if (!disarm.Success)
        {
            config.TunModeItem.EnableTun = previous;
            var restored = await _saveConfig() == 0;
            var message = $"Не удалось снять Kill Switch: {disarm.Msg ?? "неизвестная ошибка"}.";
            if (!restored) message += " Не удалось восстановить сохранённое состояние TUN.";
            return new(ConnectionOutcome.DisarmFailed, Message: message);
        }
        if (await manager.StopAndConfirmAsync())
        {
            return new(ConnectionOutcome.Disconnected);
        }
        config.TunModeItem.EnableTun = previous;
        var saved = await _saveConfig() == 0;
        return new(ConnectionOutcome.StopFailed, Message: saved
            ? "Остановка ядер не подтверждена. Повторите отключение TUN."
            : "Остановка ядер не подтверждена. Не удалось восстановить настройку TUN.");
    }
}
