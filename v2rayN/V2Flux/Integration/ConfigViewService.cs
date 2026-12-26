using System.Security.Cryptography;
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
                item.SourceHash));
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
        lock (planStore.SyncRoot)
        {
            try
            {
                if (!planStore.TryGetRunning(out var state))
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
            IncludeSubscriptionRejectInGlobal: app.V2FluxItem?.GlobalIncludeSubscriptionReject != false));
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
        headerLines.Add(BuildConversionHeader(converted, mode.ToString()));
        headerLines.Add($"# user-rules: {rules.Count(x => x.Enabled)}");
        foreach (var skipped in converted.Report.Skipped)
            headerLines.Add($"# skip: {CommentLine(skipped)}");
        foreach (var warning in converted.Report.Warnings)
            headerLines.Add($"# warning: {CommentLine(warning)}");
        headerLines.Add(string.Empty);
        return string.Join('\n', headerLines) + MaskSecrets(yaml);
    }


    public LoadedCoreConfig? GetLoadedMihomoConfig()
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state))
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
                if (!File.Exists(fallbackPath))
                {
                    fallbackPath = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-configPre.yaml");
                }
                if (!File.Exists(fallbackPath))
                {
                    return null;
                }
                return new LoadedCoreConfig(
                    "Mihomo",
                    MaskSecrets(File.ReadAllText(fallbackPath)),
                    "файл конфигурации (снимок в памяти недоступен)",
                    new DateTimeOffset(File.GetLastWriteTimeUtc(fallbackPath), TimeSpan.Zero),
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
                if (!File.Exists(path))
                {
                    return null;
                }
                yaml = File.ReadAllText(path);
                capturedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            }
            var notes = new List<string>
            {
                state.MihomoHotReloaded
                    ? "Mihomo получил этот конфиг последним hot-reload (PUT /configs); TUN не пересоздавался."
                    : "Это конфигурация, с которой Mihomo запущен (или на которую переключён) в текущей managed-паре.",
                "Секреты (пароли, ключи, controller secret) в показе скрыты.",
            };
            notes.AddRange(BuildConversionNotes(state.Converted, state.Mode));
            return new LoadedCoreConfig(
                "Mihomo",
                MaskSecrets(yaml),
                BuildConfigOrigin(state),
                capturedAt,
                state.Mode,
                notes,
                Utils.GetBinConfigPath(Global.CorePreConfigFileName),
                state.ProfileName,
                PlanHash(state),
                state.MihomoHotReloaded);
        }
    }

    public LoadedCoreConfig? GetLoadedXrayConfig()
    {
        lock (planStore.SyncRoot)
        {
            if (!planStore.TryGetRunning(out var state))
            {
                if (!CoreManager.Instance.IsManagedCoreRunning)
                {
                    return null;
                }
                var fallbackPath = Utils.GetBinConfigPath(Global.CoreConfigFileName);
                if (!File.Exists(fallbackPath))
                {
                    fallbackPath = Path.Combine(Utils.GetBinConfigPath(), "v2flux-archive", "latest-config.json");
                }
                if (!File.Exists(fallbackPath))
                {
                    return null;
                }
                var fallbackJson = FormatMaskedJson(File.ReadAllText(fallbackPath));
                if (fallbackJson is null)
                {
                    return null;
                }
                return new LoadedCoreConfig(
                    "Xray",
                    fallbackJson,
                    "файл конфигурации (снимок в памяти недоступен)",
                    new DateTimeOffset(File.GetLastWriteTimeUtc(fallbackPath), TimeSpan.Zero),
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
                if (!File.Exists(path))
                {
                    return null;
                }
                json = File.ReadAllText(path);
                capturedAt = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            }
            var formatted = FormatMaskedJson(json);
            if (formatted is null)
            {
                return null;
            }
            var notes = new List<string>
            {
                "Это адаптированный конфиг, с которым запущен Xray: входящие TUN/SOCKS/HTTP заменены локальным SOCKS-мостом v2fl-bridge, routing сведён к одному правилу «мост → основной outbound».",
                "Правила из Xray routing перенесены в Mihomo в режиме Rules; в Global подписочные правила не выводятся, при неполной конверсии действует fail-safe (часть правил/финал → Xray). Они видны в загруженном конфиге Mihomo и в предпросмотре.",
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
    }

    private static string? PlanHash(PlanState state)
        => state.Plan.SourceHash is { Length: >= 8 } hash ? hash[..8] : state.Plan.SourceHash;

    private static string BuildConfigOrigin(PlanState state)
    {
        var profile = string.IsNullOrWhiteSpace(state.ProfileName) ? "managed-профиль" : $"профиль «{state.ProfileName}»";
        var plan = PlanHash(state) is { Length: > 0 } hash ? $" · план {hash}" : string.Empty;
        return $"{profile}{plan}";
    }

    private static string BuildConversionHeader(ConvertedRules converted, string? mode = null)
    {
        var emitted = converted.Lines.Count(line => line.Length > 0 && !line.StartsWith('#'));
        var applied = string.Equals(mode, "Global", StringComparison.OrdinalIgnoreCase) ? 0 : emitted;
        var globalNote = string.Equals(mode, "Global", StringComparison.OrdinalIgnoreCase)
            ? $" (Global mode: {emitted} subscription lines not emitted)"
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
            notes.Add($"Режим Global: правила подписки ({emitted} строк) в Mihomo не выводятся; применены правила перед Global. Конверсия в плане: {status}.");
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
        try
        {
            var node = JsonNode.Parse(raw);
            if (node is null)
            {
                return null;
            }
            MaskSecretsInJson(node, keyContext: false, idContext: false, headersContext: false);
            return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            // Never fall back to raw text: it may contain credentials.
            Logging.SaveLog($"v2Flux loaded Xray config: {ex.GetType().Name}");
            return null;
        }
    }

    private static void MaskSecretsInJson(JsonNode? node, bool keyContext, bool idContext, bool headersContext)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var pair in obj.ToList())
                {
                    var name = pair.Key.ToLowerInvariant();
                    // HTTP/WS/XHTTP header maps may carry Authorization, Cookie,
                    // X-Api-Key and other credentials under arbitrary header names;
                    // mask every value under a `headers` object.
                    if (headersContext)
                    {
                        obj[pair.Key] = MaskJsonValue(pair.Value);
                        continue;
                    }
                    var isSecret = name is "password" or "pass" or "user" or "username" or "secret"
                        or "privatekey" or "private-key" or "publickey" or "public-key" or "auth" or "psk"
                        or "secretkey" or "presharedkey" or "shortid" or "uuid"
                        || (keyContext && name is "key")
                        || (idContext && name == "id");
                    if (isSecret)
                    {
                        obj[pair.Key] = MaskJsonValue(pair.Value);
                        continue;
                    }
                    MaskSecretsInJson(pair.Value,
                        keyContext || name is "settings" or "users" or "ss" or "wireguard" or "certificates",
                        idContext || name is "settings" or "users" or "vnext" or "clients",
                        headersContext: name == "headers");
                }
                break;
            case JsonArray array:
                foreach (var item in array) MaskSecretsInJson(item, keyContext, idContext, headersContext);
                break;
        }
    }

    private static JsonNode MaskJsonValue(JsonNode? value)
    {
        if (value is JsonArray array)
        {
            var masked = new JsonArray();
            foreach (var item in array) masked.Add(item is JsonValue ? "***" : MaskJsonValue(item));
            return masked;
        }
        return JsonValue.Create("***")!;
    }

    private static readonly Regex PreviewSecretLine = new(
        @"(?m)^([ \t]*(?:-[ \t]+)?(?:password|secret|private-key|public-key|username|uuid|auth|psk|short-id)[ \t]*:[ \t]*).*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static string MaskSecrets(string text)
        => PreviewSecretLine.Replace(text, "$1'***'");

}
