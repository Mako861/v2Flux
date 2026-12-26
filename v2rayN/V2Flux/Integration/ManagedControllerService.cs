using ServiceLib.Common;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

internal sealed class ManagedControllerService(PlanStore planStore)
{
    private static Config Config => ConfigTextHandler.Config;

    private static MihomoMode ResolveRunningMode(Config app, PlanState state)
    {
        var configured = app.V2FluxItem?.RoutingMode?.ToLowerInvariant();
        if (configured == "global")
        {
            return MihomoMode.Global;
        }
        if (configured is "rule" or "rules")
        {
            return MihomoMode.Rule;
        }
        return Enum.TryParse<MihomoMode>(state.Mode, ignoreCase: true, out var running) ? running : MihomoMode.Rule;
    }

    /// <summary>
    /// Applies rules / routing mode to the running Mihomo via its controller API
    /// without stopping the cores or recreating TUN. Fails when TUN settings
    /// changed or no managed plan is running, so callers can do a full reload.
    /// </summary>
    public bool IsRunningTunCompatible(CoreConfigContext? preContext)
    {
        if (preContext is null)
        {
            return false;
        }
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state))
            {
                return false;
            }
            var tun = ManagedConfigInputs.BuildTunSettings(preContext.AppConfig?.TunModeItem ?? Config.TunModeItem, preContext.AppConfig?.V2FluxItem ?? Config.V2FluxItem);
            return string.Equals(ManagedConfigInputs.TunFingerprint(tun), state.TunFingerprint, StringComparison.Ordinal);
        }
    }

    internal async Task<bool> VerifyRulesAsync(ProfileItem? preNode, CancellationToken token)
    {
        var state = preNode != null ? planStore.Prepared(preNode)
            : planStore.TryGetRunning(out var running) ? running : null;
        if (state?.RuleCheck is not { } check || string.IsNullOrEmpty(state.ControllerSecret))
        {
            return false;
        }
        try
        {
            return await check.VerifyAsync(state.ControllerPort, state.ControllerSecret, token);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            LogFailure(nameof(VerifyRulesAsync), ex);
            return false;
        }
    }

    public Task<RetResult> TryHotReloadConfigAsync()
        => CoreManager.Instance.RunHotReloadAsync(ApplyHotReloadAsync);

    private async Task<RetResult> ApplyHotReloadAsync()
    {
        string yaml;
        MihomoRuleCheck check;
        PlanState? state;
        string? semanticHash = null;
        var appliedMode = MihomoMode.Rule;
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out state))
            {
                return new RetResult(false, V2FluxText.HotReloadNotRunning, null);
            }
            if (string.IsNullOrEmpty(state.ControllerSecret) || state.ControllerPort <= 0)
            {
                return new RetResult(false, V2FluxText.HotReloadNoController, null);
            }
            var app = Config;
            var tun = ManagedConfigInputs.BuildTunSettings(app.TunModeItem, app.V2FluxItem);
            if (!string.Equals(ManagedConfigInputs.TunFingerprint(tun), state.TunFingerprint, StringComparison.Ordinal))
            {
                return new RetResult(false, V2FluxText.HotReloadTunChanged, null);
            }
            var mode = ResolveRunningMode(app, state);
            var userRules = UserRuleTextParser.Parse(app.V2FluxItem?.UserRulesText, MihomoConfigGenerator.ProxyName);
            var globalRules = UserRuleTextParser.Parse(app.V2FluxItem?.GlobalRulesText, MihomoConfigGenerator.ProxyName);
            var includeRejectInGlobal = app.V2FluxItem?.GlobalIncludeSubscriptionReject != false;
            var xrayProcessPath = ManagedConfigInputs.ResolveXrayProcessPath();
            try
            {
                var input = new MihomoGenerationInput(
                    state.Plan,
                    state.Converted,
                    userRules,
                    mode,
                    tun,
                    state.ServerDomainsOrIps,
                    state.ControllerPort,
                    xrayProcessPath,
                    state.ControllerSecret,
                    GlobalUserRules: globalRules,
                    IncludeSubscriptionRejectInGlobal: includeRejectInGlobal);
                yaml = MihomoConfigGenerator.Generate(input, out var count);
                check = MihomoRuleCheck.Create(input, count);
                semanticHash = ManagedConfigInputs.ComputeSemanticHash(state, mode, tun, xrayProcessPath, userRules, globalRules, includeRejectInGlobal);
                appliedMode = mode;
            }
            catch (Exception ex)
            {
                LogFailure(nameof(TryHotReloadConfigAsync), ex);
                return Failure(V2FluxText.HotReloadBuildFailed);
            }
        }

        // If the running plan changed while the YAML was being generated, do not
        // send an old-plan config to the new (or stopped) controller.
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var current) || !ReferenceEquals(current, state))
            {
                return new RetResult(false, V2FluxText.HotReloadPlanChanged, null);
            }
        }
        var result = await ClashApiManager.ReloadConfigAtAsync(
            $"http://127.0.0.1:{state.ControllerPort}", state.ControllerSecret, yaml);
        if (result.Success)
        {
            var verified = false;
            try
            {
                verified = await check.VerifyAsync(state.ControllerPort, state.ControllerSecret);
            }
            catch (Exception ex)
            {
                LogFailure(nameof(MihomoRuleCheck), ex);
            }
            if (!verified)
            {
                lock (planStore.SyncRoot) state.ConfigSemanticHash = null;
                Logging.SaveLog("v2Flux: could not confirm active Mihomo rules after reload");
                return Failure(V2FluxText.HotReloadRulesNotConfirmed);
            }
            lock (planStore.SyncRoot)
            {
                // Only record the snapshot on the exact plan it was generated
                // for; a concurrent profile switch may have replaced running.
                if (planStore.TryGetRunning(out var running) && ReferenceEquals(running, state) && running.ControllerPort > 0)
                {
                    running.RuleCheck = check;
                    running.Mode = appliedMode.ToString();
                    // The on-disk configPre.json is not rewritten by PUT /configs;
                    // keep the exact hot-reloaded YAML for the "loaded config" view.
                    running.GeneratedMihomoYaml = yaml;
                    running.MihomoHotReloaded = true;
                    running.MihomoReloadedAtUtc = DateTimeOffset.UtcNow;
                    running.ConfigSemanticHash = semanticHash ?? running.ConfigSemanticHash;
                }
            }
            Logging.SaveLog($"v2Flux hot reload verified (mode={appliedMode}, rules={check.Count}, custom={check.Rules.Count}, first={check.Start + 1})");
        }
        return result;
    }

    private static RetResult Failure(string message) => new(false, message, null);

    private static void LogFailure(string operation, Exception ex)
        => Logging.SaveLog($"ManagedControllerService.{operation}: {ex.GetType().Name}");
}
