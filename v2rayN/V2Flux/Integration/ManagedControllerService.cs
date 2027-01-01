using System.Text.Json;
using V2Flux.Guard;
using System.Text.Json.Nodes;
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

internal sealed class ManagedControllerService
{
    private readonly PlanStore planStore;
    private readonly Func<string, string, string, Task<RetResult>> _reloadConfig;
    private readonly Func<int, string, CancellationToken, Task<JsonDocument>> _fetchRules;
    private readonly TimeSpan _verifyRetryDelay;

    internal ManagedControllerService(
        PlanStore planStore,
        Func<string, string, string, Task<RetResult>>? reloadConfig = null,
        Func<int, string, CancellationToken, Task<JsonDocument>>? fetchRules = null,
        TimeSpan? verifyRetryDelay = null)
    {
        this.planStore = planStore;
        _reloadConfig = reloadConfig ?? ((url, secret, yaml) => ClashApiManager.ReloadConfigAtAsync(url, secret, yaml));
        _fetchRules = fetchRules ?? ((port, secret, token) => MihomoRuleCheck.FetchLiveRulesAsync(port, secret, token));
        _verifyRetryDelay = verifyRetryDelay ?? TimeSpan.FromMilliseconds(250);
    }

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
            if (!planStore.TryGetRunning(out var state) || state.RulesConfirmationPending)
            {
                return false;
            }
            var tun = ManagedConfigInputs.BuildTunSettings(preContext.AppConfig?.TunModeItem ?? Config.TunModeItem, preContext.AppConfig?.V2FluxItem ?? Config.V2FluxItem);
            return string.Equals(ManagedConfigInputs.TunFingerprint(tun), state.TunFingerprint, StringComparison.Ordinal);
        }
    }

    internal async Task<bool> VerifyRulesAsync(ProfileItem? preNode, CancellationToken token)
    {
        PlanState? state;
        MihomoRuleCheck? check;
        MihomoRuleCheck? pendingCheck;
        bool pending;
        int port;
        string? secret;
        lock (planStore.SyncRoot)
        {
            state = preNode != null ? planStore.Prepared(preNode)
                : planStore.TryGetRunning(out var running) ? running : null;
            if (state is null || string.IsNullOrEmpty(state.ControllerSecret))
            {
                return false;
            }
            check = state.RuleCheck;
            pending = preNode is null && state.RulesConfirmationPending;
            pendingCheck = pending ? state.PendingRuleCheck : null;
            port = state.ControllerPort;
            secret = state.ControllerSecret;
            if (check is null && pendingCheck is null)
            {
                return false;
            }
        }
        try
        {
            using var doc = await _fetchRules(port, secret, token);
            if (!doc.RootElement.TryGetProperty("rules", out var rules))
            {
                return false;
            }
            if (pending)
            {
                return ReconcilePendingRules(state, pendingCheck, check, rules);
            }
            return check?.Matches(rules) == true;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            LogFailure(nameof(VerifyRulesAsync), ex);
            return false;
        }
    }

    private bool ReconcilePendingRules(PlanState state, MihomoRuleCheck? pendingCheck, MihomoRuleCheck? confirmedCheck, JsonElement rules)
    {
        if (pendingCheck?.Matches(rules) == true)
        {
            lock (planStore.SyncRoot)
            {
                if (planStore.TryGetRunning(out var running) && ReferenceEquals(running, state) && running.ControllerPort > 0)
                {
                    if (ReferenceEquals(running.PendingRuleCheck, pendingCheck))
                    {
                        running.RuleCheck = pendingCheck;
                        running.Mode = running.PendingMode ?? running.Mode;
                        running.GeneratedMihomoYaml = running.PendingMihomoYaml ?? running.GeneratedMihomoYaml;
                        running.MihomoHotReloaded = true;
                        running.MihomoReloadedAtUtc = DateTimeOffset.UtcNow;
                        running.ConfigSemanticHash = running.PendingConfigSemanticHash ?? running.ConfigSemanticHash;
                        running.ClearPendingReload();
                    }
                }
            }
            return true;
        }
        if (confirmedCheck?.Matches(rules) == true)
        {
            lock (planStore.SyncRoot)
            {
                if (planStore.TryGetRunning(out var running) && ReferenceEquals(running, state)
                    && ReferenceEquals(running.PendingRuleCheck, pendingCheck))
                {
                    running.ConfigSemanticHash ??= running.PendingPreviousSemanticHash;
                    running.ClearPendingReload();
                }
            }
            return true;
        }
        return false;
    }

    public Task<RetResult> TryHotReloadConfigAsync()
        => CoreManager.Instance.RunHotReloadAsync(ApplyHotReloadAsync);

    internal async Task<RetResult> ApplyHotReloadAsync()
    {
        string yaml;
        MihomoRuleCheck check;
        MihomoRuleCheck? previousCheck;
        PlanState? state;
        int port;
        string secret;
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
            port = state.ControllerPort;
            secret = state.ControllerSecret;
            previousCheck = state.RuleCheck;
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
            var guardSnapshot = GuardRegistry.Default.GetSnapshot();
            var input = new MihomoGenerationInput(
                state.Plan,
                state.Converted,
                userRules,
                mode,
                tun,
                state.ServerDomainsOrIps,
                port,
                xrayProcessPath,
                secret,
                GlobalUserRules: globalRules,
                IncludeSubscriptionRejectInGlobal: includeRejectInGlobal,
                Guard: guardSnapshot);
            yaml = MihomoConfigGenerator.Generate(input, out _, out var expectedRules);
            check = MihomoRuleCheck.Create(input, expectedRules);
            semanticHash = ManagedConfigInputs.ComputeSemanticHash(state, mode, tun, xrayProcessPath, userRules, globalRules, includeRejectInGlobal, guardSnapshot);
            appliedMode = mode;
        }
        catch (Exception ex)
        {
            LogFailure(nameof(TryHotReloadConfigAsync), ex);
            return Failure(V2FluxText.HotReloadBuildFailed);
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
        var result = await _reloadConfig($"http://127.0.0.1:{port}", secret, yaml);
        if (!result.Success)
        {
            return result;
        }

        lock (planStore.SyncRoot)
        {
            if (planStore.TryGetRunning(out var running) && ReferenceEquals(running, state))
            {
                running.RulesConfirmationPending = true;
                running.PendingRuleCheck = check;
                running.PendingMihomoYaml = yaml;
                running.PendingMode = appliedMode.ToString();
                running.PendingConfigSemanticHash = semanticHash;
                running.PendingPreviousSemanticHash ??= running.ConfigSemanticHash;
                running.PendingAttemptAtUtc = DateTimeOffset.UtcNow;
                running.ConfigSemanticHash = null;
            }
        }

        // Retry only the read-back check (never repeat PUT /configs).
        var status = await VerifyReloadWithRetryAsync(port, secret, check, previousCheck);
        if (status == ReloadVerifyStatus.ConfirmedNew)
        {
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
                    running.ClearPendingReload();
                }
            }
            Logging.SaveLog($"v2Flux hot reload verified (mode={appliedMode}, rules={check.Count}, custom={check.Rules.Count}, first={check.Start + 1})");
            return result;
        }

        if (status == ReloadVerifyStatus.ConfirmedOld)
        {
            lock (planStore.SyncRoot)
            {
                if (planStore.TryGetRunning(out var running) && ReferenceEquals(running, state)
                    && ReferenceEquals(running.PendingRuleCheck, check))
                {
                    running.ConfigSemanticHash ??= running.PendingPreviousSemanticHash;
                    running.ClearPendingReload();
                }
            }
        }

        Logging.SaveLog("v2Flux: could not confirm active Mihomo rules after reload");
        return new RetResult(false, V2FluxText.HotReloadRulesNotConfirmed, ReloadVerifyStatus.Unconfirmed);
    }

    internal enum ReloadVerifyStatus
    {
        Unconfirmed,
        ConfirmedNew,
        ConfirmedOld
    }

    private async Task<ReloadVerifyStatus> VerifyReloadWithRetryAsync(
        int port,
        string secret,
        MihomoRuleCheck newCheck,
        MihomoRuleCheck? oldCheck)
    {
        var sawOld = false;
        const int maxAttempts = 4;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            sawOld = false;
            if (attempt > 0 && _verifyRetryDelay > TimeSpan.Zero)
            {
                await Task.Delay(TimeSpan.FromTicks(_verifyRetryDelay.Ticks * attempt));
            }
            try
            {
                using var doc = await _fetchRules(port, secret, CancellationToken.None);
                if (!doc.RootElement.TryGetProperty("rules", out var rules))
                {
                    continue;
                }
                if (newCheck.Matches(rules))
                {
                    return ReloadVerifyStatus.ConfirmedNew;
                }
                if (oldCheck?.Matches(rules) == true)
                {
                    sawOld = true;
                    continue;
                }
            }
            catch (Exception ex)
            {
                LogFailure(nameof(MihomoRuleCheck), ex);
            }
        }
        return sawOld ? ReloadVerifyStatus.ConfirmedOld : ReloadVerifyStatus.Unconfirmed;
    }

    private static readonly HttpClient ControllerPatchClient = CreateControllerPatchClient();

    private static HttpClient CreateControllerPatchClient()
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public async Task<bool> SetFindProcessModeAsync(string mode)
    {
        if (mode is not ("strict" or "always" or "off"))
        {
            return false;
        }
        int port;
        string secret;
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state) || state.ControllerPort <= 0 || string.IsNullOrEmpty(state.ControllerSecret))
            {
                return false;
            }
            port = state.ControllerPort;
            secret = state.ControllerSecret;
        }
        try
        {
            var payload = new JsonObject { ["find-process-mode"] = mode }.ToJsonString();
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"http://127.0.0.1:{port}/configs")
            {
                Content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", secret);
            using var response = await ControllerPatchClient.SendAsync(request).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            LogFailure(nameof(SetFindProcessModeAsync), ex);
            return false;
        }
    }

    private static RetResult Failure(string message) => new(false, message, null);

    private static void LogFailure(string operation, Exception ex)
        => Logging.SaveLog($"ManagedControllerService.{operation}: {ex.GetType().Name}");
}
