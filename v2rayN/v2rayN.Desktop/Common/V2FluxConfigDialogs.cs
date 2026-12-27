using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using ServiceLib.Common;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Opens the read-only config viewer for previews or for the configurations
/// currently loaded by the managed Mihomo/Xray pair.
/// </summary>
public static class V2FluxConfigDialogs
{
    public static Task ShowLoadedMihomoAsync(Window owner) => ShowLoadedAsync(owner, mihomo: true);

    public static Task ShowLoadedXrayAsync(Window owner) => ShowLoadedAsync(owner, mihomo: false);

    public static async Task ShowActiveProfileRulesAsync(Window owner)
    {
        try
        {
            var activeProfile = await ConfigTextHandler.GetDefaultServer();
            var snapshot = V2FluxHost.ConfigView.GetActiveProfileRules(activeProfile);
            if (snapshot is null)
            {
                NoticeManager.Instance.SendMessageAndEnqueue(Loc.Get("V2F_ActiveProfileRulesEmpty"));
                return;
            }
            var window = new V2FluxProfileRulesWindow(snapshot);
            await window.ShowDialog(owner);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxConfigDialogs.ShowActiveProfileRules", ex);
            var detail = ex.Message.Length > 160 ? ex.Message[..160] : ex.Message;
            NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_ConfigOpenFailed", ex.GetType().Name, detail));
        }
    }

    public static async Task ShowPreviewAsync(
        Window owner,
        string title,
        string content,
        string? subtitle = null,
        IReadOnlyList<string>? notes = null,
        V2FluxCodeKind kind = V2FluxCodeKind.Plain)
    {
        try
        {
            var window = new V2FluxConfigPreviewWindow(title, content, subtitle, notes, kind);
            await window.ShowDialog(owner);
        }
        catch (Exception ex) when (kind != V2FluxCodeKind.Plain)
        {
            // Highlighting/layout must never prevent viewing a loaded config:
            // retry once as plain read-only text and keep the diagnostic.
            Logging.SaveLog("V2FluxConfigDialogs.ShowPreview(plain fallback)", ex);
            var plain = new V2FluxConfigPreviewWindow(title, content, subtitle, notes, V2FluxCodeKind.Plain);
            await plain.ShowDialog(owner);
        }
    }

    private static async Task ShowLoadedAsync(Window owner, bool mihomo)
    {
        try
        {
            var config = mihomo
                ? V2FluxHost.ConfigView.GetLoadedMihomoConfig()
                : V2FluxHost.ConfigView.GetLoadedXrayConfig();
            if (config is null)
            {
                var running = ConnectionService.Instance.IsManagedCoreRunning;
                Logging.SaveLog($"V2FluxConfigDialogs: loaded {(mihomo ? "Mihomo" : "Xray")} config is null (managedRunning={running})");
                NoticeManager.Instance.SendMessageEx(mihomo
                    ? (running
                        ? Loc.Get("V2F_MihomoMissing")
                        : Loc.Get("V2F_MihomoStopped"))
                    : (running
                        ? Loc.Get("V2F_XrayMissing")
                        : Loc.Get("V2F_XrayStopped")));
                return;
            }
            var status = config.HotReloaded ? Loc.Get("V2F_HotReloadLabel") : Loc.Get("V2F_LoadedAtStart");
            var mode = string.IsNullOrWhiteSpace(config.Mode)
                ? string.Empty
                : Loc.Format("V2F_ConfigMode", config.Mode);
            var subtitle = $"{config.Source} • {config.CapturedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} • {status}{mode}";
            var notes = config.Notes?.ToList() ?? [];
            if (!string.IsNullOrWhiteSpace(config.FilePath))
            {
                notes.Insert(0, config.HotReloaded
                    ? Loc.Format("V2F_ConfigSnapshot", config.FilePath)
                    : Loc.Format("V2F_ConfigLoadedFile", config.FilePath));
            }
            var kind = mihomo ? V2FluxCodeKind.Yaml : V2FluxCodeKind.Json;
            await ShowPreviewAsync(owner, Loc.Format("V2F_ConfigLoaded", config.Core), config.Content, subtitle, notes, kind);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxConfigDialogs.ShowLoaded", ex);
            var detail = ex.Message.Length > 160 ? ex.Message[..160] : ex.Message;
            NoticeManager.Instance.SendMessageEx(Loc.Format("V2F_ConfigOpenFailed", ex.GetType().Name, detail));
        }
    }
}
