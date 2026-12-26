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
        _rawMode = raw;
        gridRules.IsVisible = !raw;
        panelRaw.IsVisible = raw;
        btnToggleRaw.Content = raw ? Loc.Get("V2F_Table") : Loc.Get("V2F_S128");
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
        if (txtRawStatus is not null)
        {
            RefreshRawStatus();
        }
    }

    private void RefreshRawStatus()
    {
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

    private IBrush? ThemeBrush(string key)
        => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush
            ? brush
            : Application.Current?.TryFindResource(key, ActualThemeVariant, out var appVal) == true ? appVal as IBrush : null;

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
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(CurrentDocumentText());
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ExportDone"));
        }
        catch (Exception ex)
        {
            txtError.Text = Loc.Format("V2F_ExportFailed", ex.GetType().Name);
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
            txtError.Text = Loc.Get("V2F_CheckImport");
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ImportDone"));
        }
        catch (Exception ex)
        {
            txtError.Text = Loc.Format("V2F_ImportFailed", ex.GetType().Name);
        }
    }

    private async void BtnPreview_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        try
        {
            RefreshRowErrors();
            var text = CurrentDocumentText();
            var host = V2FluxHost.Current;
            var yaml = _globalRules
                ? (host as V2FluxHostImpl)?.BuildPreviewMihomoConfig(userRulesText: null, globalRulesText: text)
                : host.BuildPreviewMihomoConfig(text);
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
                yaml = host.BuildPreviewMihomoConfig(
                    activeProfile,
                    userRulesText: _globalRules ? null : text,
                    globalRulesText: _globalRules ? text : null);
                if (yaml is null)
                {
                    NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_MissingSource"));
                    return;
                }
                beforeStart = true;
            }
            var previewTitle = _globalRules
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
    }

    private async void BtnSave_Click(object? sender, RoutedEventArgs e)
    {
        if (_saving)
        {
            return;
        }
        _saving = true;
        btnSave.IsEnabled = false;
        txtError.Text = string.Empty;
        try
        {
            var text = CurrentDocumentText();
            var globalRules = _globalRules;
            var result = await RuleSaveService.Instance.SaveAsync(text, globalRules);
            var error = RuleSaveFeedback.Show(result, globalRules);
            if (error is not null)
            {
                txtError.Text = error;
                return;
            }

            // Keep edits made while the save or reload was in progress.
            if (_globalRules == globalRules && CurrentDocumentText() == text)
            {
                LoadFromText(text);
                SetRawText(SerializeDocument());
                ClearUndo();
            }
        }
        catch (Exception ex)
        {
            txtError.Text = Loc.Format("V2F_SaveException", ex.GetType().Name);
        }
        finally
        {
            _saving = false;
            btnSave.IsEnabled = true;
        }
    }
}
