#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.Text;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Integration;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxRulesView
{
    private void ToggleRawMode() => SetRawMode(!_rawMode);

    private void SetRawMode(bool raw)
    {
        if (_rawMode == raw)
        {
            return;
        }
        if (raw)
        {
            SetRawText(SerializeDocument());
        }
        else
        {
            LoadFromText(GetRawText());
        }
        Draft.Raw = raw;
        ShowEditorMode();
    }

    private void ShowEditorMode()
    {
        RefreshUndo();
        var raw = _rawMode;
        gridRules.IsVisible = !raw;
        panelRaw.IsVisible = raw;
        btnToggleRaw.Content = raw ? Loc.Get("V2F_Table") : Loc.Get("V2F_S128");
        btnToggleRaw.Classes.Set("v2f-btn-accent", raw);
        btnToggleRaw.Classes.Set("v2f-btn-ghost", !raw);
        if (raw)
        {
            txtRawEditor.Focus();
            RefreshRawStatus();
            RefreshRawCaret();
        }
    }

    private void UpdateLoadedButtons()
    {
        var host = V2FluxHost.Current;
        var mihomoAvailable = host.GetLoadedMihomoConfig() is not null;
        var xrayAvailable = host.GetLoadedXrayConfig() is not null;
        btnLoadedMihomo.IsEnabled = mihomoAvailable;
        btnLoadedXray.IsEnabled = xrayAvailable;
        ToolTip.SetTip(btnLoadedMihomo, mihomoAvailable
            ? Loc.Get("V2F_MihomoTooltip")
            : Loc.Get("V2F_ManagedOnly"));
        ToolTip.SetTip(btnLoadedXray, xrayAvailable
            ? Loc.Get("V2F_XrayTooltip")
            : Loc.Get("V2F_ManagedOnly"));
    }

    private async Task ShowLoadedConfigAsync(bool mihomo)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        if (mihomo)
        {
            await V2FluxConfigDialogs.ShowLoadedMihomoAsync(owner);
        }
        else
        {
            await V2FluxConfigDialogs.ShowLoadedXrayAsync(owner);
        }
    }

    private void RawText_Changed(object? sender, EventArgs e)
    {
        _rawTimer.Stop();
        if (_rawMode) _rawTimer.Start();
    }

    private void RefreshRawStatus()
    {
        _rawTimer.Stop();
        if (txtRawStatus is null || txtRawErrorCount is null || txtRawFirstError is null || emptyState is null || txtRawEditor is null)
        {
            return;
        }
        var text = GetRawText();
        var entries = UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName);
        var rules = entries.Where(x => x.Kind is UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule).ToList();
        var enabledErrors = entries.Where(x => x.Kind == UserRuleEntryKind.Rule && x.Error is not null).ToList();
        var invalid = entries.Where(x => x.Kind == UserRuleEntryKind.Invalid).ToList();
        var errors = enabledErrors.Count + invalid.Count;
        txtRawStatus.Text = Loc.Format("V2F_RawCount", rules.Count(x => x.Enabled), rules.Count(x => !x.Enabled));
        txtRawErrorCount.Text = Loc.Format("V2F_Errors", errors);
        var danger = ThemeBrush("V2FluxDangerBrush");
        var muted = ThemeBrush("V2FluxDimBrush");
        txtRawErrorCount.Foreground = errors > 0 ? danger : muted;
        var first = enabledErrors.Concat(invalid).OrderBy(x => x.LineNumber).FirstOrDefault();
        txtRawFirstError.Text = first is not null
            ? Loc.Format("V2F_LineError", first.LineNumber, first.Error)
            : Loc.Get("V2F_RawValid");
        txtRawFirstError.Foreground = first is not null ? danger : muted;
        emptyState.IsVisible = string.IsNullOrWhiteSpace(text);
    }

    private void RefreshRawCaret()
    {
        if (txtRawCaret is null || txtRawEditor?.TextArea is null)
        {
            return;
        }
        var caret = txtRawEditor.TextArea.Caret;
        txtRawCaret.Text = Loc.Format("V2F_Caret", caret.Line, caret.Column);
    }

    private IBrush? ThemeBrush(string key) => V2FluxBrushes.Resolve(this, key);

    private string GetRawText() => txtRawEditor?.Text ?? string.Empty;

    private void SetRawText(string text)
    {
        if (txtRawEditor is not null && txtRawEditor.Text != text)
        {
            txtRawEditor.Text = text;
        }
        RefreshRawStatus();
    }

    private string CurrentDocumentText()
        => _rawMode ? GetRawText() : SerializeDocument();

    internal static async Task WriteExportAsync(Stream output, string text)
    {
        await using var stream = output;
        if (stream.CanSeek)
        {
            stream.Position = 0;
            stream.SetLength(0);
        }
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
        await writer.WriteAsync(text);
    }

    private async Task ExportRulesAsync()
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                return;
            }
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.Get("V2F_ExportRules"),
                SuggestedFileName = _globalRules ? "v2flux-global-rules.txt" : "v2flux-rules.txt",
                FileTypeChoices = [new FilePickerFileType(Loc.Get("V2F_TextFile")) { Patterns = ["*.txt"] }],
            });
            if (file is null)
            {
                return;
            }
            var text = CurrentDocumentText();
            await WriteExportAsync(await file.OpenWriteAsync(), text);
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ExportDone"));
        }
        catch (Exception ex)
        {
            SetBannerError(Loc.Format("V2F_ExportFailed", ex.GetType().Name));
        }
    }

    private async Task ImportRulesAsync()
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null)
            {
                return;
            }
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("V2F_ImportRules"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Loc.Get("V2F_TextFile")) { Patterns = ["*.txt"] }],
            });
            if (files.Count == 0)
            {
                return;
            }
            string content;
            await using (var stream = await files[0].OpenReadAsync())
            using (var reader = new StreamReader(stream))
            {
                content = await reader.ReadToEndAsync();
            }
            if (!string.IsNullOrWhiteSpace(CurrentDocumentText()))
            {
                var confirmed = await UI.ShowYesNo(Loc.Get("V2F_ConfirmReplace"));
                if (confirmed != ButtonResult.Yes)
                {
                    return;
                }
            }
            LoadFromText(content);
            SetRawText(SerializeDocument());
            ClearUndo();
            SetBannerError(Loc.Get("V2F_CheckImport"));
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ImportDone"));
        }
        catch (Exception ex)
        {
            SetBannerError(Loc.Format("V2F_ImportFailed", ex.GetType().Name));
        }
    }

    private void BtnPreview_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        try
        {
            RefreshRowErrors();
            var text = CurrentDocumentText();
            var global = _globalRules;
            var host = V2FluxHost.Current;
            var yaml = await Task.Run(() => global
                ? host.BuildPreviewMihomoConfig(userRulesText: null, globalRulesText: text)
                : host.BuildPreviewMihomoConfig(text));
            var beforeStart = false;
            if (yaml is null)
            {
                var activeProfile = await ConfigTextHandler.GetDefaultServer();
                if (activeProfile is null)
                {
                    NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_NoActive"));
                    return;
                }
                if (!host.IsV2Flux(activeProfile))
                {
                    NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ManagedPreview"));
                    return;
                }
                yaml = await Task.Run(() => host.BuildPreviewMihomoConfig(
                    activeProfile,
                    userRulesText: global ? null : text,
                    globalRulesText: global ? text : null));
                if (yaml is null)
                {
                    NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_MissingSource"));
                    return;
                }
                beforeStart = true;
            }
            var previewTitle = global
                ? Loc.Get("V2F_GlobalPreview")
                : Loc.Get("V2F_MihomoPreview");
            var subtitle = beforeStart
                ? Loc.Get("V2F_PreviewBefore")
                : Loc.Get("V2F_PreviewRunning");
            await V2FluxConfigDialogs.ShowPreviewAsync(
                owner,
                previewTitle,
                yaml,
                subtitle,
                [
                    Loc.Get("V2F_PreviewRouting"),
                    Loc.Get("V2F_PreviewRedacted")
                ],
                V2FluxCodeKind.Yaml);
        }
        catch (Exception ex)
        {
            NoticeManager.Instance.SendMessageEx(Loc.Format("V2F_PreviewFailed", ex.GetType().Name));
        }
    });

    private void BtnSave_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_saving)
        {
            return;
        }
        _saving = true;
        btnSave.IsEnabled = false;
        SetBannerError(string.Empty);
        var saveFailed = false;
        try
        {
            var text = CurrentDocumentText();
            var globalRules = _globalRules;
            var result = await SaveDraftAsync(text, globalRules);
            if (result.Outcome == RuleSaveOutcome.Conflict)
            {
                saveFailed = true;
                if (_globalRules == globalRules) SetBannerError(Loc.Get("V2F_RulesConflict"));
                return;
            }
            if (result.Outcome is RuleSaveOutcome.Applied or RuleSaveOutcome.Unconfirmed or RuleSaveOutcome.RestartRequired or RuleSaveOutcome.Inactive or RuleSaveOutcome.ApplyFailed)
            {
                UpdateLoadedButtons();
            }
            var error = RuleSaveFeedback.Show(result, globalRules);
            if (error is not null)
            {
                saveFailed = true;
                if (_globalRules == globalRules) SetBannerError(error);
                return;
            }

            // Keep edits made while the save or reload was in progress.
            if (_globalRules == globalRules && CurrentDocumentText() == text)
            {
                Draft.CleanText = CurrentDocumentText();
                ClearUndo();
                _closeDialog?.Invoke();
            }
        }
        catch (Exception ex)
        {
            saveFailed = true;
            SetBannerError(Loc.Format("V2F_SaveException", ex.GetType().Name));
        }
        finally
        {
            _saving = false;
            btnSave.IsEnabled = true;
            SyncDraft(preserveError: saveFailed);
        }
    });
}
