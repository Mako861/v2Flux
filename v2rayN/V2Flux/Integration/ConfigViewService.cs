using System.Security.Cryptography;
using V2Flux.Guard;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ServiceLib;
using ServiceLib.Common;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

internal sealed class ConfigViewService(PlanStore planStore)
{
    private static Config Config => ConfigTextHandler.Config;

    public string? BuildPreviewMihomoConfig(string? userRulesText)
        => BuildPreviewMihomoConfig(userRulesText, globalRulesText: null);

    /// <summary>
    /// Pre-start preview for the supplied managed profile. The source is read
    /// and converted in memory only: PlanStore, archive, runtime files, ports
    /// and the running pair are never touched. Ports and bridge/protect/
    /// controller credentials are placeholders (the YAML header says so) and
    /// all secrets are masked before returning.
    /// </summary>
    public string? BuildPreviewMihomoConfig(ProfileItem node, string? userRulesText = null, string? globalRulesText = null)
    {
        try
        {
            if (node is null || !ManagedProfilePolicy.IsManagedProfile(node) || string.IsNullOrWhiteSpace(node.Address))
            {
                return null;
            }
            var sourcePath = ManagedConfigInputs.ResolveSourcePath(node.Address);
            if (!File.Exists(sourcePath))
            {
                return null;
            }
            var item = XrayPayloadParser.Parse(ServiceLib.V2Flux.Security.V2FluxSecretFiles.ReadAllText(sourcePath)).FirstOrDefault();
            if (item is null)
            {
                return null;
            }

            var (bridgePort, protectPort, controllerPort) = ResolvePreviewPorts();
            var adapted = XrayConfigAdapter.Adapt(item.Source, new AdapterOptions(
                bridgePort,
                "preview-" + Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"),
                protectPort,
                RandomNumberGenerator.GetBytes(16),
                item.SourceHash,
                ManagedConfigInputs.ShouldUseDirectXrayEgress(Config)
                    ? PhysicalInterfaceDetector.DetectDefaultInterface(V2FluxConstants.TunDeviceName)
                    : null));
            var (converted, serverDomains) = ManagedConfigInputs.ConvertRouting(item.Source, adapted.Plan, adapted.OutboundProtocols);
            var profileName = string.IsNullOrWhiteSpace(node.Remarks) ? item.Remarks : node.Remarks;
            return BuildPreviewConfig(adapted.Plan, converted, serverDomains, profileName,
                beforeStart: true, controllerPort, ManagedConfigInputs.NewControllerSecret(), Config, userRulesText, globalRulesText);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"ConfigViewService.{nameof(BuildPreviewMihomoConfig)}: {ex.GetType().Name}");
            return null;
        }
    }

    public string? BuildPreviewMihomoConfig(string? userRulesText, string? globalRulesText)
    {
        try
        {
            if (planStore.RunningSnapshot() is not { } state)
            {
                return null;
            }
            return BuildPreviewConfig(state.Plan, state.Converted, state.ServerDomainsOrIps,
                state.ProfileName, beforeStart: false, state.ControllerPort, state.ControllerSecret,
                Config, userRulesText, globalRulesText);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"ConfigViewService.{nameof(BuildPreviewMihomoConfig)}: {ex.GetType().Name}");
            return null;
        }
    }

    private static MihomoMode ResolvePreviewMode(Config app, string? globalRulesText)
        // A Global editor preview shows the Global mode even if Rule is currently active.
        => globalRulesText is not null || string.Equals(app.V2FluxItem?.RoutingMode, "global", StringComparison.OrdinalIgnoreCase)
            ? MihomoMode.Global
            : MihomoMode.Rule;

    /// <summary>
    /// Chooses preview-only placeholder ports. Nothing is bound, probed or
    /// stored; when a managed pair is running the placeholders are shifted so
    /// the preview cannot be mistaken for the live configuration.
    /// </summary>
    private (int BridgePort, int ProtectPort, int ControllerPort) ResolvePreviewPorts()
    {
        var reserved = new HashSet<int>();
        if (planStore.TryGetRunning(out var running))
        {
            reserved.Add(running.Plan.BridgePort);
            reserved.Add(running.Plan.ProtectPort);
            if (running.ControllerPort > 0) reserved.Add(running.ControllerPort);
        }
        var bridge = ManagedConfigInputs.DefaultBridgePort;
        while (reserved.Contains(bridge)) bridge++;
        var protect = ManagedConfigInputs.DefaultProtectPort;
        while (reserved.Contains(protect) || protect == bridge) protect++;
        var controller = ManagedConfigInputs.PreviewControllerPort;
        while (reserved.Contains(controller) || controller == bridge || controller == protect) controller++;
        return (bridge, protect, controller);
    }

    /// <summary>
    /// Builds the preview document shared by the running and pre-start paths:
    /// same mode/user/global-rule semantics and the same conversion notes. Only
    /// the header differs so the pre-start preview clearly says that ports and
    /// credentials are placeholders.
    /// </summary>
    private static string BuildPreviewConfig(
        BridgePlan plan,
        ConvertedRules converted,
        IReadOnlyList<string> serverDomains,
        string? profileName,
        bool beforeStart,
        int controllerPort,
        string? controllerSecret,
        Config app,
        string? userRulesText,
        string? globalRulesText)
    {
        var tun = ManagedConfigInputs.BuildTunSettings(app.TunModeItem, app.V2FluxItem);
        var xrayProcessPath = ManagedConfigInputs.ResolveXrayProcessPath();
        var mode = ResolvePreviewMode(app, globalRulesText);
        var rules = UserRuleTextParser.Parse(userRulesText ?? app.V2FluxItem?.UserRulesText, MihomoConfigGenerator.ProxyName);
        var globalRules = UserRuleTextParser.Parse(globalRulesText ?? app.V2FluxItem?.GlobalRulesText, MihomoConfigGenerator.ProxyName);
        var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
            plan,
            converted,
            rules,
            mode,
            tun,
            serverDomains,
            controllerPort,
            xrayProcessPath,
            controllerSecret,
            GlobalUserRules: globalRules,
            IncludeSubscriptionRejectInGlobal: app.V2FluxItem?.GlobalIncludeSubscriptionReject != false,
            Guard: GuardRegistry.Default.GetSnapshot()));
        var headerLines = new List<string>();
        if (beforeStart)
        {
            headerLines.Add("# v2Flux preview config before start: the managed profile is not running yet");
            headerLines.Add("# ports and bridge/protect/controller credentials below are placeholders and will be assigned at start");
            if (!string.IsNullOrWhiteSpace(profileName))
                headerLines.Add($"# profile: {CommentLine(profileName)}");
            headerLines.Add($"# placeholder ports: bridge={plan.BridgePort}, protect={plan.ProtectPort}, controller={controllerPort}");
            headerLines.Add("# secrets are masked below as '***'");
        }
        else
        {
            headerLines.Add("# v2Flux preview config: what will be applied (not the currently loaded config)");
        }
        headerLines.Add($"# mode: {mode}");
        headerLines.Add(BuildConversionHeader(converted, mode, app.V2FluxItem?.GlobalIncludeSubscriptionReject != false));
        headerLines.Add($"# user-rules: {(mode == MihomoMode.Global ? globalRules : rules).Count(x => x.Enabled)}");
        foreach (var skipped in converted.Report.Skipped)
            headerLines.Add($"# skip: {CommentLine(skipped)}");
        foreach (var warning in converted.Report.Warnings)
            headerLines.Add($"# warning: {CommentLine(warning)}");
        headerLines.Add(string.Empty);
        return string.Join('\n', headerLines) + ConfigSecretMasker.MaskYaml(yaml, maskNetworkIdentifiers: false);
    }


    public ActiveProfileRulesSnapshot? GetActiveProfileRules(ProfileItem? fallbackProfile = null)
    {
        if (planStore.RunningSnapshot() is { } state)
        {
            var effective = !string.IsNullOrWhiteSpace(state.GeneratedMihomoYaml)
                ? ParseEffectiveMihomoYaml(state.GeneratedMihomoYaml)
                : ParseConvertedLines(state.Converted.Lines);
            return new ActiveProfileRulesSnapshot(
                string.IsNullOrWhiteSpace(state.ProfileName) ? "v2Flux" : state.ProfileName,
                FromRunningPlan: true,
                state.Converted.Report.Incomplete,
                effective,
                state.Converted.Report.Skipped.Select(CommentLine).ToList(),
                state.Converted.Report.Warnings.Select(CommentLine).ToList());
        }

        if (fallbackProfile is null
            || !ManagedProfilePolicy.IsManagedProfile(fallbackProfile)
            || string.IsNullOrWhiteSpace(fallbackProfile.Address))
        {
            return null;
        }

        try
        {
            var sourcePath = ManagedConfigInputs.ResolveSourcePath(fallbackProfile.Address);
            if (!File.Exists(sourcePath))
            {
                return null;
            }
            var item = XrayPayloadParser.Parse(ServiceLib.V2Flux.Security.V2FluxSecretFiles.ReadAllText(sourcePath)).FirstOrDefault();
            if (item is null)
            {
                return null;
            }
            var (bridgePort, protectPort, controllerPort) = ResolvePreviewPorts();
            var adapted = XrayConfigAdapter.Adapt(item.Source, new AdapterOptions(
                bridgePort,
                "rules-view-" + Guid.NewGuid().ToString("N"),
                Guid.NewGuid().ToString("N"),
                protectPort,
                RandomNumberGenerator.GetBytes(16),
                item.SourceHash,
                ManagedConfigInputs.ShouldUseDirectXrayEgress(Config)
                    ? PhysicalInterfaceDetector.DetectDefaultInterface(V2FluxConstants.TunDeviceName)
                    : null));
            var (converted, serverDomains) = ManagedConfigInputs.ConvertRouting(item.Source, adapted.Plan, adapted.OutboundProtocols);
            var tun = ManagedConfigInputs.BuildTunSettings(Config.TunModeItem, Config.V2FluxItem);
            var xrayProcessPath = ManagedConfigInputs.ResolveXrayProcessPath();
            var mode = ResolvePreviewMode(Config, globalRulesText: null);
            var userRules = UserRuleTextParser.Parse(Config.V2FluxItem?.UserRulesText, MihomoConfigGenerator.ProxyName);
            var globalRules = UserRuleTextParser.Parse(Config.V2FluxItem?.GlobalRulesText, MihomoConfigGenerator.ProxyName);
            var yaml = MihomoConfigGenerator.Generate(new MihomoGenerationInput(
                adapted.Plan,
                converted,
                userRules,
                mode,
                tun,
                serverDomains,
                controllerPort,
                xrayProcessPath,
                ManagedConfigInputs.NewControllerSecret(),
                GlobalUserRules: globalRules,
                IncludeSubscriptionRejectInGlobal: Config.V2FluxItem?.GlobalIncludeSubscriptionReject != false,
                Guard: GuardRegistry.Default.GetSnapshot()));
            var profileName = string.IsNullOrWhiteSpace(fallbackProfile.Remarks) ? item.Remarks : fallbackProfile.Remarks;
            return new ActiveProfileRulesSnapshot(
                string.IsNullOrWhiteSpace(profileName) ? "v2Flux" : profileName,
                FromRunningPlan: false,
                converted.Report.Incomplete,
                ParseEffectiveMihomoYaml(yaml),
                converted.Report.Skipped.Select(CommentLine).ToList(),
                converted.Report.Warnings.Select(CommentLine).ToList());
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"ConfigViewService.{nameof(GetActiveProfileRules)}: {ex.GetType().Name}");
            return null;
        }
    }

    internal static IReadOnlyList<SubscriptionRuleEntry> ParseEffectiveMihomoYaml(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return [];
        }

        var result = new List<SubscriptionRuleEntry>();
        var regions = new Stack<string>();
        var inRules = false;
        var order = 0;

        foreach (var raw in yaml.Split('\n'))
        {
            var trimmed = raw.Trim();
            if (!inRules)
            {
                if (trimmed == "rules:")
                {
                    inRules = true;
                }
                continue;
            }

            if (trimmed.Length == 0)
            {
                continue;
            }
            if (!raw.StartsWith(' ') && !raw.StartsWith('\t') && !trimmed.StartsWith('#') && !trimmed.StartsWith('-'))
            {
                break;
            }

            if (trimmed.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
            {
                var title = trimmed.Length > 7 ? trimmed[7..].Trim() : string.Empty;
                regions.Push(CommentLine(title));
                continue;
            }
            if (trimmed.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase))
            {
                if (regions.Count > 0)
                {
                    regions.Pop();
                }
                continue;
            }
            if (trimmed.StartsWith('#') || !trimmed.StartsWith('-'))
            {
                continue;
            }

            var line = trimmed[1..].Trim();
            if (line.Length >= 2 && line[0] == '\'' && line[^1] == '\'')
            {
                line = line[1..^1].Replace("''", "'");
            }
            else if (line.Length >= 2 && line[0] == '"' && line[^1] == '"')
            {
                line = line[1..^1];
            }

            var flags = string.Empty;
            if (line.EndsWith(",no-resolve", StringComparison.OrdinalIgnoreCase))
            {
                flags = "no-resolve";
                line = line[..^11];
            }

            var firstComma = line.IndexOf(',');
            if (firstComma <= 0)
            {
                continue;
            }
            var lastComma = line.LastIndexOf(',');
            string type;
            string value;
            string rawPolicy;
            if (lastComma == firstComma)
            {
                type = line[..firstComma].Trim();
                value = string.Empty;
                rawPolicy = line[(firstComma + 1)..].Trim();
            }
            else
            {
                type = line[..firstComma].Trim();
                value = line[(firstComma + 1)..lastComma].Trim();
                rawPolicy = line[(lastComma + 1)..].Trim();
            }

            var policy = string.Equals(rawPolicy, MihomoConfigGenerator.ProxyName, StringComparison.OrdinalIgnoreCase)
                ? "PROXY"
                : rawPolicy;

            order++;
            result.Add(new(order, regions.Count > 0 ? regions.Peek() : string.Empty, type, value, policy, flags, IsMarker: false));
        }

        return result;
    }

    internal static IReadOnlyList<SubscriptionRuleEntry> ParseConvertedLines(IReadOnlyList<string> lines)
    {
        var result = new List<SubscriptionRuleEntry>(lines.Count);
        var regions = new Stack<string>();
        var order = 0;

        foreach (var rawLine in lines)
        {
            var line = rawLine?.Trim() ?? string.Empty;
            if (line.Length == 0)
            {
                continue;
            }

            if (line == XrayRuleConverter.UserUpRulesInsertion)
            {
                result.Add(new(0, CurrentSection(regions), "MARKER", "USER_UP_RULES", string.Empty, string.Empty, IsMarker: true));
                continue;
            }
            if (line == XrayRuleConverter.UserDownRulesInsertion)
            {
                result.Add(new(0, CurrentSection(regions), "MARKER", "USER_DOWN_RULES", string.Empty, string.Empty, IsMarker: true));
                continue;
            }
            if (line == XrayRuleConverter.UserRulesInsertion)
            {
                result.Add(new(0, CurrentSection(regions), "MARKER", "USER_RULES", string.Empty, string.Empty, IsMarker: true));
                continue;
            }

            if (line.StartsWith("#region", StringComparison.OrdinalIgnoreCase))
            {
                var title = line.Length > 7 ? line[7..].Trim() : string.Empty;
                regions.Push(CommentLine(title));
                continue;
            }
            if (line.StartsWith("#endregion", StringComparison.OrdinalIgnoreCase))
            {
                if (regions.Count > 0)
                {
                    regions.Pop();
                }
                continue;
            }
            if (line.StartsWith('#'))
            {
                continue;
            }

            var flags = string.Empty;
            if (line.EndsWith(",no-resolve", StringComparison.OrdinalIgnoreCase))
            {
                flags = "no-resolve";
                line = line[..^11];
            }

            var firstComma = line.IndexOf(',');
            var lastComma = line.LastIndexOf(',');
            if (firstComma <= 0 || lastComma <= firstComma)
            {
                continue;
            }

            var type = line[..firstComma].Trim();
            var value = line[(firstComma + 1)..lastComma].Trim();
            var rawPolicy = line[(lastComma + 1)..].Trim();
            var policy = string.Equals(rawPolicy, MihomoConfigGenerator.ProxyName, StringComparison.OrdinalIgnoreCase)
                ? "PROXY"
                : rawPolicy;

            order++;
            result.Add(new(order, CurrentSection(regions), type, value, policy, flags, IsMarker: false));
        }

        return result;

        static string CurrentSection(Stack<string> stack) => stack.Count > 0 ? stack.Peek() : string.Empty;
    }

    public LoadedCoreConfig? GetLoadedMihomoConfig()
    {
        if (planStore.RunningSnapshot() is not { } state)
        {
            // A failed hot-switch can invalidate the in-memory plan while the
            // old Mihomo/TUN pair is still alive. Never leave the user without
            // any way to inspect the configuration: fall back to the runtime
            // file and say clearly that it may be stale after a hot-reload.
            if (!CoreManager.Instance.IsManagedCoreRunning)
            {
                return null;
            }
            var fallbackPath = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
            if (!TryReadDiskSnapshot(fallbackPath, out var fallbackYaml, out var fallbackCapturedAt))
            {
                fallbackPath = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-configPre.yaml");
                if (!TryReadDiskSnapshot(fallbackPath, out fallbackYaml, out fallbackCapturedAt))
                {
                    return null;
                }
            }
            return new LoadedCoreConfig(
                "Mihomo",
                ConfigSecretMasker.MaskYaml(fallbackYaml, maskNetworkIdentifiers: false),
                "файл конфигурации (снимок в памяти недоступен)",
                fallbackCapturedAt,
                null,
                [
                    "Снимок конфигурации в памяти недоступен; показан файл configPre.json с диска. После hot-reload он может быть устаревшим.",
                    "Секреты (пароли, ключи, controller secret) в показе скрыты."
                ],
                fallbackPath,
                null,
                null,
                false);
        }
        var yaml = state.GeneratedMihomoYaml;
        var capturedAt = state.MihomoReloadedAtUtc ?? state.LoadedAtUtc;
        if (string.IsNullOrWhiteSpace(yaml))
        {
            var path = Utils.GetBinConfigPath(Global.CorePreConfigFileName);
            if (!TryReadDiskSnapshot(path, out yaml, out capturedAt))
            {
                return null;
            }
        }
        var notes = new List<string>();
        if (state.RulesConfirmationPending)
        {
            notes.Add("Последнее обновление правил отправлено в Mihomo, но активные правила не подтверждены. Ниже показан последний подтверждённый снимок.");
        }
        notes.Add(state.MihomoHotReloaded
            ? "Mihomo получил этот конфиг последним hot-reload (PUT /configs); TUN не пересоздавался."
            : "Это конфигурация, с которой Mihomo запущен (или на которую переключён) в текущей managed-паре.");
        notes.Add("Секреты (пароли, ключи, controller secret) в показе скрыты.");
        notes.AddRange(BuildConversionNotes(state.Converted, state.Mode));
        return new LoadedCoreConfig(
            "Mihomo",
            ConfigSecretMasker.MaskYaml(yaml, maskNetworkIdentifiers: false),
            BuildConfigOrigin(state),
            capturedAt,
            state.Mode,
            notes,
            Utils.GetBinConfigPath(Global.CorePreConfigFileName),
            state.ProfileName,
            PlanHash(state),
            state.MihomoHotReloaded);
    }

    internal static bool TryReadDiskSnapshot(string path, out string content, out DateTimeOffset lastWriteUtc)
    {
        content = string.Empty;
        lastWriteUtc = default;
        try
        {
            content = File.ReadAllText(path);
            lastWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public LoadedCoreConfig? GetLoadedXrayConfig()
    {
        if (planStore.RunningSnapshot() is not { } state)
        {
            if (!CoreManager.Instance.IsManagedCoreRunning)
            {
                return null;
            }
            var fallbackPath = Utils.GetBinConfigPath(Global.CoreConfigFileName);
            if (!TryReadDiskSnapshot(fallbackPath, out var rawFallbackJson, out var fallbackCapturedAt))
            {
                fallbackPath = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-config.json");
                if (!TryReadDiskSnapshot(fallbackPath, out rawFallbackJson, out fallbackCapturedAt))
                {
                    return null;
                }
            }
            var fallbackJson = FormatMaskedJson(rawFallbackJson);
            if (fallbackJson is null)
            {
                return null;
            }
            return new LoadedCoreConfig(
                "Xray",
                fallbackJson,
                "файл конфигурации (снимок в памяти недоступен)",
                fallbackCapturedAt,
                null,
                [
                    "Снимок конфигурации в памяти недоступен; показан файл config.json с диска.",
                    "Секреты (пароли, ключи, UUID) в показе скрыты."
                ],
                fallbackPath,
                null,
                null,
                false);
        }
        var json = state.AdaptedXrayJson;
        // Xray is not restarted by a rules hot-reload; use the pair load time.
        var capturedAt = state.LoadedAtUtc;
        if (string.IsNullOrWhiteSpace(json))
        {
            var path = Utils.GetBinConfigPath(Global.CoreConfigFileName);
            if (!TryReadDiskSnapshot(path, out json, out capturedAt))
            {
                return null;
            }
        }
        var formatted = FormatMaskedJson(json);
        if (formatted is null)
        {
            return null;
        }
        var notes = new List<string>
        {
            "Это адаптированный конфиг, с которым запущен Xray: входящие TUN/SOCKS/HTTP заменены локальным SOCKS-мостом v2fl-bridge, routing сведён к одному правилу «мост → основной outbound».",
            "Правила из Xray routing перенесены в Mihomo в режиме Rules; в Global остаются DIRECT и разрешённые настройками REJECT, при неполной конверсии действует fail-safe (часть правил/финал → Xray). Они видны в загруженном конфиге Mihomo и в предпросмотре.",
            "Секреты (пароли, ключи, UUID) в показе скрыты.",
        };
        return new LoadedCoreConfig(
            "Xray",
            formatted,
            BuildConfigOrigin(state),
            capturedAt,
            state.Mode,
            notes,
            Utils.GetBinConfigPath(Global.CoreConfigFileName),
            state.ProfileName,
            PlanHash(state),
            false);
    }

    private static string? PlanHash(PlanState state)
        => state.Plan.SourceHash is { Length: >= 8 } hash ? hash[..8] : state.Plan.SourceHash;

    private static string BuildConfigOrigin(PlanState state)
    {
        var profile = string.IsNullOrWhiteSpace(state.ProfileName) ? "managed-профиль" : $"профиль «{state.ProfileName}»";
        var plan = PlanHash(state) is { Length: > 0 } hash ? $" · план {hash}" : string.Empty;
        var pending = state.RulesConfirmationPending ? " (активные правила не подтверждены)" : string.Empty;
        return $"{profile}{plan}{pending}";
    }

    private static string BuildConversionHeader(ConvertedRules converted, MihomoMode mode, bool includeReject)
    {
        var emitted = converted.Lines.Count(line => line.Length > 0 && !line.StartsWith('#'));
        var applied = MihomoConfigGenerator.CountSubscriptionRules(converted, mode, includeReject);
        var globalNote = mode == MihomoMode.Global
            ? $" (Global mode: {emitted - applied} subscription lines not emitted)"
            : string.Empty;
        return $"# subscription-rules: {applied} lines{globalNote}, skipped={converted.Report.Skipped.Count}, warnings={converted.Report.Warnings.Count}, incomplete={converted.Report.Incomplete.ToString().ToLowerInvariant()}";
    }

    private static IReadOnlyList<string> BuildConversionNotes(ConvertedRules converted, string? mode = null)
    {
        var report = converted.Report;
        var emitted = converted.Lines.Count(line => line.Length > 0 && !line.StartsWith('#'));
        var status = report.Incomplete
            ? "неполная (fail-safe: финал → Xray; поздние правила подписки не применены)"
            : "полная";
        var notes = new List<string>();
        if (string.Equals(mode, "Global", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add($"Режим Global. Из {emitted} строк подписки в конфигурацию попадают DIRECT и, если включено, REJECT. Конверсия в плане: {status}.");
        }
        else
        {
            notes.Add($"Правила из Xray routing → Mihomo: {emitted} строк правил; пропущено правил: {report.Skipped.Count}; конверсия {status}.");
        }
        foreach (var skipped in report.Skipped) notes.Add($"Пропуск: {CommentLine(skipped)}");
        foreach (var warning in report.Warnings) notes.Add($"Предупреждение: {CommentLine(warning)}");
        return notes;
    }

    private static string CommentLine(string text)
        => new(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    private static string? FormatMaskedJson(string raw)
    {
        var masked = ConfigSecretMasker.MaskJsonForView(raw);
        if (masked is null)
        {
            // Never fall back to raw text: it may contain credentials.
            Logging.SaveLog("v2Flux loaded Xray config: failed to parse JSON for masking");
        }
        return masked;
    }

}
