using System.Security.Cryptography;
using V2Flux.Guard;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Enums;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.CoreConfigs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using System.Text;
using V2Flux.Core;

namespace V2Flux.Integration;

internal sealed class ManagedPlanService(PlanStore planStore, Action<string, string, string>? archive = null)
{
    private readonly Action<string, string, string> _archive = archive ?? ConfigArchiveService.ArchiveConfig;
    private const string PreIdPrefix = "v2fl-pre-";

    public ProfileItem? CreateTunPreCore(ProfileItem node, Config config)
    {
        if (!ManagedProfilePolicy.IsManagedProfile(node))
        {
            return null;
        }
        // Do not mutate the live TUN setting here. The UI preflight acquires
        // privileges first; CoreManager rejects a managed start without them.
        lock (planStore.GenerationGate)
        {
            var excluded = new HashSet<int>();
            if (planStore.TryGetRunning(out var current))
            {
                excluded.Add(current.Plan.BridgePort);
                excluded.Add(current.Plan.ProtectPort);
                excluded.Add(current.ControllerPort);
            }
            else
            {
                excluded.Add(GetControllerPort(config));
            }
            if (planStore.TryGet(node.IndexId, out var previousCandidate))
            {
                excluded.Add(previousCandidate.Plan.BridgePort);
                excluded.Add(previousCandidate.Plan.ProtectPort);
            }
            var bridgePort = PortUtils.GetFreeLoopbackPort(ManagedConfigInputs.DefaultBridgePort, excluded);
            excluded.Add(bridgePort);
            var protectPort = PortUtils.GetFreeLoopbackPort(ManagedConfigInputs.DefaultProtectPort, excluded);

            var directInterface = ManagedConfigInputs.ShouldUseDirectXrayEgress(config)
                ? PhysicalInterfaceDetector.DetectDefaultInterface(V2FluxConstants.TunDeviceName)
                : null;
            Logging.SaveLog($"v2Flux Xray egress: {(directInterface is not null ? $"direct via '{directInterface}'" : "fallback SOCKS5 v2fl-protect")}");

            var plan = new BridgePlan(
                bridgePort,
                Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"),
                protectPort,
                Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
                string.Empty,
                string.Empty,
                string.Empty,
                directInterface);
            // Keep the controller secret stable for the duration of one app run:
            // Mihomo's controller ignores a changed secret on hot reload, and the
            // profile hot-switch relies on the same auth before/after promotion.
            var preId = PreIdPrefix + Guid.NewGuid().ToString("N");
            lock (planStore.SyncRoot)
            {
                planStore.TryGetRunning(out var running);
                if (!ReferenceEquals(current, running))
                    return null;
                var controllerSecret = running?.ControllerSecret ?? ManagedConfigInputs.NewControllerSecret();
                var state = new PlanState { Plan = plan, ControllerSecret = controllerSecret, ProfileId = node.IndexId, ProfileName = node.Remarks };
                planStore.Set(node.IndexId, preId, state);
            }

            return new ProfileItem
            {
                IndexId = preId,
                CoreType = ECoreType.mihomo,
                ConfigType = EConfigType.SOCKS,
                Address = Global.Loopback,
                Port = bridgePort,
                Remarks = "v2Flux TUN"
            };
        }
    }

    public RetResult GenerateAdaptedXrayConfig(ProfileItem node, string fileName)
    {
        RetResult result;
        (string Kind, string Content, string Hash)? pendingArchive;
        lock (planStore.GenerationGate) (result, pendingArchive) = Adapt(node);
        if (pendingArchive is { } item) _archive(item.Kind, item.Content, item.Hash);
        return result;
    }

    private (RetResult Result, (string Kind, string Content, string Hash)? Archive) Adapt(ProfileItem node)
    {
        try
        {
            if (!ManagedProfilePolicy.IsManagedProfile(node))
            {
                return (Failure("Profile is not managed by v2Flux."), null);
            }
            if (!planStore.TryGet(node.IndexId, out var state))
            {
                return (Failure("v2Flux runtime plan was not initialized."), null);
            }

            lock (planStore.SyncRoot)
            {
                if (!planStore.IsCandidate(state)) return (Failure("Xray candidate changed."), null);
                state.IsAdapted = false;
            }
            var sourcePath = ManagedConfigInputs.ResolveSourcePath(node.Address);
            if (!File.Exists(sourcePath))
            {
                return (Failure("v2Flux source configuration was not found."), null);
            }

            var item = XrayPayloadParser.Parse(ServiceLib.V2Flux.Security.V2FluxSecretFiles.ReadAllText(sourcePath)).FirstOrDefault()
                ?? throw new InvalidOperationException("Xray payload has no configurations.");
            var key = Convert.FromBase64String(state.Plan.ProtectKeyBase64);
            var adapted = XrayConfigAdapter.Adapt(item.Source, new AdapterOptions(
                state.Plan.BridgePort,
                state.Plan.BridgeUser,
                state.Plan.BridgePass,
                state.Plan.ProtectPort,
                key,
                item.SourceHash,
                state.Plan.DirectInterface));
            var (converted, serverDomains) = ManagedConfigInputs.ConvertRouting(item.Source, adapted.Plan, adapted.OutboundProtocols);
            var warningCount = adapted.Warnings.Count + item.Warnings.Count;
            if (warningCount > 0) Logging.SaveLog($"v2Flux adaptation warnings: {warningCount}");
            if (converted.Report.Incomplete)
            {
                Logging.SaveLog($"v2Flux routing conversion incomplete: skipped={converted.Report.Skipped.Count}");
            }
            var json = adapted.Config.ToJsonString();
            lock (planStore.SyncRoot)
            {
                if (!planStore.IsCandidate(state)) return (Failure("Xray candidate changed."), null);
                state.Plan = adapted.Plan;
                state.Converted = converted;
                state.ServerDomainsOrIps = serverDomains;
                state.AdaptedXrayJson = json;
                state.IsAdapted = true;
            }

            return (new RetResult(true, "v2Flux Xray configuration generated.", json), ("config", json, adapted.Plan.SourceHash));
        }
        catch (Exception ex)
        {
            LogFailure(nameof(GenerateAdaptedXrayConfig), ex);
            return (Failure("Failed to generate v2Flux Xray configuration."), null);
        }
    }

    public RetResult GenerateMihomoConfig(CoreConfigContext preContext, string fileName)
    {
        RetResult result;
        (string Kind, string Content, string Hash)? pendingArchive;
        Func<RetResult>? commitPrepared;
        lock (planStore.GenerationGate) (result, pendingArchive, commitPrepared) = GeneratePre(preContext);
        if (pendingArchive is { } item) _archive(item.Kind, item.Content, item.Hash);
        return commitPrepared is not null ? commitPrepared() : result;
    }

    public bool IsCandidateRedundant(ProfileItem preNode)
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var running) || string.IsNullOrEmpty(running.ConfigSemanticHash))
            {
                return false;
            }
            var found = string.IsNullOrEmpty(preNode.IndexId)
                ? planStore.TryGet(preNode.Port, out var candidate)
                : planStore.TryGet(preNode.IndexId, out candidate);
            if (!found || candidate.Plan.BridgePort != preNode.Port)
            {
                return false;
            }
            return !string.IsNullOrEmpty(candidate.ConfigSemanticHash)
                && string.Equals(running.ProfileId, candidate.ProfileId, StringComparison.Ordinal)
                && string.Equals(running.ConfigSemanticHash, candidate.ConfigSemanticHash, StringComparison.Ordinal)
                && string.Equals(running.Plan.SourceHash, candidate.Plan.SourceHash, StringComparison.Ordinal);
        }
    }

    public void DiscardCandidate(ProfileItem preNode)
    {
        lock (planStore.SyncRoot)
        {
            planStore.DiscardCandidate(preNode.IndexId, preNode.Port);
        }
    }

    public string? GetPreparedValidationKey(ProfileItem? node)
    {
        if (node is null)
        {
            return null;
        }
        lock (planStore.SyncRoot)
        {
            if (planStore.Prepared(node) is { } prepared && !string.IsNullOrEmpty(prepared.ConfigSemanticHash))
            {
                return prepared.ConfigSemanticHash;
            }
            if (!string.IsNullOrEmpty(node.IndexId) && planStore.TryGet(node.IndexId, out var state) && state.IsAdapted)
            {
                if (node.CoreType == ECoreType.mihomo)
                {
                    return string.IsNullOrEmpty(state.ConfigSemanticHash) ? null : state.ConfigSemanticHash;
                }
                return $"{state.Plan.SourceHash}|{state.Plan.DirectInterface ?? string.Empty}";
            }
            return null;
        }
    }

    private (RetResult Result, (string Kind, string Content, string Hash)? Archive, Func<RetResult>? CommitPrepared) GeneratePre(CoreConfigContext preContext)
    {
        try
        {
            var node = preContext.Node;
            var found = string.IsNullOrEmpty(node.IndexId) ? planStore.TryGet(node.Port, out var state) : planStore.TryGet(node.IndexId, out state);
            if (!found || !state.IsAdapted || node.Port != state.Plan.BridgePort)
            {
                return (Failure("v2Flux runtime plan was not found for the Mihomo pre-core."), null, null);
            }

            // v2RayN UI exposes Default/disabled/native/hijack; Mihomo only
            // understands fake-ip/redir-host. Default to fake-ip for all modes
            // that do not explicitly request redir-host.
            var tun = ManagedConfigInputs.BuildTunSettings(preContext.AppConfig.TunModeItem, preContext.AppConfig.V2FluxItem);
            var xrayProcessPath = ManagedConfigInputs.ResolveXrayProcessPath();
            var mode = ResolveMode(preContext);
            var userRules = UserRuleTextParser.Parse(preContext.AppConfig.V2FluxItem?.UserRulesText, MihomoConfigGenerator.ProxyName);
            var globalRules = UserRuleTextParser.Parse(preContext.AppConfig.V2FluxItem?.GlobalRulesText, MihomoConfigGenerator.ProxyName);
            var includeRejectInGlobal = preContext.AppConfig.V2FluxItem?.GlobalIncludeSubscriptionReject != false;
            // The current Mihomo may still own this port. Never bind it while
            // preparing a candidate; publish the credentials only on start.
            var controllerPort = planStore.TryGetRunning(out var running)
                ? running.ControllerPort
                : GetControllerPort(preContext.AppConfig);
            var guardSnapshot = GuardRegistry.Default.GetSnapshot();
            var input = new MihomoGenerationInput(
                state.Plan,
                state.Converted,
                userRules,
                mode,
                tun,
                state.ServerDomainsOrIps,
                controllerPort,
                xrayProcessPath,
                state.ControllerSecret,
                GlobalUserRules: globalRules,
                IncludeSubscriptionRejectInGlobal: includeRejectInGlobal,
                Guard: guardSnapshot);
            var yaml = MihomoConfigGenerator.Generate(input, out _, out var expectedRules);
            var check = MihomoRuleCheck.Create(input, expectedRules);
            var emittedRuleLines = MihomoConfigGenerator.CountSubscriptionRules(state.Converted, mode, includeRejectInGlobal);
            var header = string.Join('\n',
                "# v2Flux generated config",
                $"# mode: {mode}",
                $"# routing: {SanitizeHeaderValue(preContext.RoutingItem?.Remarks)}",
                $"# subscription-rules: {emittedRuleLines} lines",
                $"# skipped-rules: {state.Converted.Report.Skipped.Count}",
                $"# warnings: {state.Converted.Report.Warnings.Count}",
                $"# incomplete: {state.Converted.Report.Incomplete.ToString().ToLowerInvariant()}",
                $"# user-rules: {(mode == MihomoMode.Global ? globalRules : userRules).Count(x => x.Enabled)}",
                string.Empty);
            yaml = header + yaml;
            MihomoConfigGenerator.ValidateYaml(yaml);
            var hash = ManagedConfigInputs.ComputeSemanticHash(state, mode, tun, xrayProcessPath, userRules, globalRules, includeRejectInGlobal, guardSnapshot);
            return (
                new RetResult(true, "v2Flux Mihomo configuration generated.", yaml),
                ("configPre", yaml, state.Plan.SourceHash),
                () =>
                {
                    lock (planStore.SyncRoot)
                    {
                        if (!planStore.IsCandidate(state)) return Failure("Mihomo candidate changed.");
                        state.GeneratedMihomoYaml = yaml;
                        state.RuleCheck = check;
                        state.MihomoHotReloaded = false;
                        state.ControllerPort = controllerPort;
                        state.TunFingerprint = ManagedConfigInputs.TunFingerprint(tun);
                        state.Mode = mode.ToString();
                        state.ConfigSemanticHash = hash;
                        planStore.MarkPrepared(state);
                    }
                    return new RetResult(true, "v2Flux Mihomo configuration generated.", yaml);
                });
        }
        catch (Exception ex)
        {
            LogFailure(nameof(GenerateMihomoConfig), ex);
            return (Failure("Failed to generate v2Flux Mihomo configuration."), null, null);
        }
    }

    internal static string SanitizeHeaderValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "unknown";
        }
        var builder = new StringBuilder(value.Length);
        var lastWasSpace = true;
        foreach (var ch in value)
        {
            if (ch is '\r' or '\n' or '\u2028' or '\u2029' or '\u0085' || ch < 0x20 || ch == 0x7F)
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }
            builder.Append(ch);
            lastWasSpace = false;
        }
        var sanitized = builder.ToString().Trim();
        return sanitized.Length == 0 ? "unknown" : sanitized;
    }

    private static MihomoMode ResolveMode(CoreConfigContext preContext)
    {
        // The v2Flux routing selector (Global/Rules) is authoritative. The
        // v2RayN routing item is only a fallback for old configs.
        var configured = preContext.AppConfig.V2FluxItem?.RoutingMode?.ToLowerInvariant();
        if (configured == "global")
        {
            return MihomoMode.Global;
        }
        if (configured == "rule" || configured == "rules")
        {
            return MihomoMode.Rule;
        }

        var routing = preContext.RoutingItem;
        if (routing?.Remarks?.Contains("Global", StringComparison.OrdinalIgnoreCase) == true
            || (routing is not null && routing.RuleNum == 0 && string.IsNullOrWhiteSpace(routing.RuleSet)))
        {
            return MihomoMode.Global;
        }
        return MihomoMode.Rule;
    }

    private static int GetControllerPort(Config config)
    {
        // In the application, StatePort2 was initialized before loading any cores.
        // Headless callers can use the configured port without probing or binding it.
        if (ConfigTextHandler.Config.Inbound is not null && ConfigTextHandler.Config.TunModeItem is not null)
        {
            return AppManager.Instance.StatePort2;
        }

        var localPort = config.Inbound?.FirstOrDefault(x => x.Protocol == nameof(EInboundProtocol.socks))?.LocalPort ?? 10808;
        return localPort + (int)EInboundProtocol.api2 + (config.TunModeItem?.EnableTun == true ? 1 : 0);
    }

    public void PromoteStarted(ProfileItem preNode)
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryPromote(preNode.IndexId, preNode.Port, out var state))
            {
                throw new InvalidOperationException("The started Mihomo pre-core does not match the prepared plan.");
            }

            state.LoadedAtUtc = DateTimeOffset.UtcNow;
            state.PublishedGeneration = ServiceLib.Manager.CoreManager.Instance.LoadGeneration;
            state.MihomoReloadedAtUtc = null;
            state.MihomoHotReloaded = false;
            state.ClearPendingReload();
            ClashApiManager.Instance.SetControllerSecret(state.ControllerSecret);
        }
    }

    public void ClearRunningController()
    {
        lock (planStore.SyncRoot)
        {
            planStore.InvalidateRunning();
            ClashApiManager.Instance.SetControllerSecret(null);
        }
    }

    public string? GetRunningMihomoYaml()
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state) || state.RulesConfirmationPending)
            {
                return null;
            }
            return state.GeneratedMihomoYaml;
        }
    }

    public void OnHotSwitchRolledBack()
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state))
            {
                return;
            }
            // The old pair was just restored/reloaded; both configs are current
            // again and the old "hot-reloaded" marker must not linger.
            state.LoadedAtUtc = DateTimeOffset.UtcNow;
            state.PublishedGeneration = ServiceLib.Manager.CoreManager.Instance.LoadGeneration;
            state.MihomoReloadedAtUtc = null;
            state.MihomoHotReloaded = false;
            state.ClearPendingReload();
        }
    }

    private static RetResult Failure(string message) => new(false, message, null);

    private static void LogFailure(string operation, Exception ex)
        => Logging.SaveLog($"ManagedPlanService.{operation}: {ex.GetType().Name}");
}
