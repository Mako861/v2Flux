using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Integration;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxRulesView : ReactiveUserControl<MainWindowViewModel>
{
    private readonly List<UserRuleEntry> _entries = [];
    private readonly ObservableCollection<RuleRow> _rows = [];
    private bool _globalRules;
    private bool _rawMode;
    private bool _saving;
    private bool _forceShowV2Flux;
    private bool _forceShowV2RayN;
    private bool _updatingRoutingCombo;
    private string _search = string.Empty;
    private Action? _undoLastAction;

    public IReadOnlyList<string> RuleTypes { get; } = UserRuleTextParser.SupportedTypes
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public IReadOnlyList<string> Policies { get; } = ["DIRECT", "PROXY", "REJECT"];

    public V2FluxRulesView()
    {
        InitializeComponent();

        gridRules.ItemsSource = _rows;
        RulesRawEditorTheme.Style(txtRawEditor);
        RulesRawEditorTheme.AttachColorizer(txtRawEditor, ActualThemeVariant);
        ActualThemeVariantChanged += (_, _) =>
        {
            RulesRawEditorTheme.AttachColorizer(txtRawEditor, ActualThemeVariant);
            RefreshRawStatus();
        };
        txtRawEditor.TextArea.Caret.PositionChanged += (_, _) => RefreshRawCaret();

        btnSetRules.Click += (_, _) => SwitchRuleSet(globalRules: false);
        btnSetGlobal.Click += (_, _) => SwitchRuleSet(globalRules: true);
        btnToggleRaw.Click += (_, _) => ToggleRawMode();
        btnApplyRaw.Click += (_, _) =>
        {
            LoadFromText(GetRawText());
            SetRawMode(false);
        };
        btnFormatRaw.Click += (_, _) =>
        {
            LoadFromText(GetRawText());
            SetRawText(SerializeDocument());
            RefreshRawStatus();
        };

        btnAdd.Click += (_, _) => AddNewRule();
        btnPickApp.Click += async (_, _) => await PickPathRuleAsync(folderMode: false);
        btnPickFolder.Click += async (_, _) => await PickPathRuleAsync(folderMode: true);
        btnDuplicate.Click += (_, _) => DuplicateSelected();
        btnUndoLast.Click += (_, _) => RunUndo();
        btnImportRules.Click += async (_, _) => await ImportRulesAsync();
        btnExportRules.Click += async (_, _) => await ExportRulesAsync();

        btnPreview.Click += BtnPreview_Click;
        btnLoadedMihomo.Click += async (_, _) => await ShowLoadedConfigAsync(mihomo: true);
        btnLoadedXray.Click += async (_, _) => await ShowLoadedConfigAsync(mihomo: false);
        btnReset.Click += (_, _) => ReloadCurrentRuleSet();
        btnSave.Click += BtnSave_Click;

        btnEngineV2Flux.Click += (_, _) =>
        {
            _forceShowV2Flux = true;
            _forceShowV2RayN = false;
            UpdateDynamicModeVisibility();
        };
        btnEngineV2RayN.Click += (_, _) =>
        {
            _forceShowV2Flux = false;
            _forceShowV2RayN = true;
            UpdateDynamicModeVisibility();
        };
        btnToggleV2FluxEditor.Click += (_, _) =>
        {
            _forceShowV2Flux = !_forceShowV2Flux;
            UpdateDynamicModeVisibility();
        };
        cmbV2RayNRouting.SelectionChanged += (_, _) =>
        {
            if (_updatingRoutingCombo || cmbV2RayNRouting.SelectedItem is not RoutingItem item)
            {
                return;
            }
            if (!ReferenceEquals(StatusBarViewModel.Instance.SelectedRouting, item))
            {
                StatusBarViewModel.Instance.SelectedRouting = item;
            }
        };

        txtSearch.TextChanged += (_, _) =>
        {
            _search = txtSearch.Text?.Trim() ?? string.Empty;
            RebuildRows();
        };

        ReloadCurrentRuleSet();
        UpdateLoadedButtons();
        RefreshRawCaret();

        this.WhenActivated(disposables =>
        {
            var status = StatusBarViewModel.Instance;

            if (ViewModel is not null)
            {
                this.BindCommand(ViewModel, vm => vm.RoutingSettingCmd, v => v.btnOpenV2RayNRouting)
                    .DisposeWith(disposables);
            }

            status.WhenAnyValue(x => x.IsV2FluxRoutingMode)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    UpdateDynamicModeVisibility();
                    UpdateLoadedButtons();
                })
                .DisposeWith(disposables);

            status.WhenAnyValue(x => x.SelectedRouting)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(item =>
                {
                    _updatingRoutingCombo = true;
                    try
                    {
                        cmbV2RayNRouting.ItemsSource = status.RoutingItems;
                        cmbV2RayNRouting.SelectedItem = item;
                    }
                    finally
                    {
                        _updatingRoutingCombo = false;
                    }
                })
                .DisposeWith(disposables);

            UpdateDynamicModeVisibility();
            UpdateLoadedButtons();
        });
    }

    private void UpdateDynamicModeVisibility()
    {
        var isV2Flux = StatusBarViewModel.Instance.IsV2FluxRoutingMode;
        var showClassic = _forceShowV2RayN || (!isV2Flux && !_forceShowV2Flux);
        var showV2Flux = _forceShowV2Flux || (isV2Flux && !_forceShowV2RayN);

        btnEngineV2Flux.Classes.Set("active", showV2Flux && !showClassic);
        btnEngineV2RayN.Classes.Set("active", showClassic);
        txtRulesKicker.Text = isV2Flux ? "V2FLUX · МАРШРУТИЗАЦИЯ MIHOMO" : "V2RAYN · КЛАССИЧЕСКИЕ ПРАВИЛА";
        txtRulesActiveBadge.Text = isV2Flux ? "Активен профиль: v2Flux" : "Активен профиль: v2RayN";

        panelV2RayNRouting.IsVisible = showClassic;
        panelV2FluxEditor.IsVisible = showV2Flux;
        btnToggleV2FluxEditor.Content = _forceShowV2Flux
            ? "Скрыть правила v2Flux"
            : "Показать правила v2Flux";
        Grid.SetRow(panelV2FluxEditor, showClassic ? 3 : 2);
        Grid.SetRowSpan(panelV2FluxEditor, showClassic ? 1 : 2);
    }

    private void SwitchRuleSet(bool globalRules)
    {
        if (_globalRules == globalRules)
        {
            return;
        }
        _globalRules = globalRules;
        btnSetRules.Classes.Set("active", !_globalRules);
        btnSetGlobal.Classes.Set("active", _globalRules);
        ClearUndo();
        ReloadCurrentRuleSet();
    }

    private void ReloadCurrentRuleSet()
    {
        var settings = ConfigTextHandler.Config.V2FluxItem;
        LoadFromText((_globalRules ? settings?.GlobalRulesText : settings?.UserRulesText) ?? string.Empty);
        SetRawText(SerializeDocument());
        txtError.Text = string.Empty;
        UpdateStatus();
        RefreshRawStatus();
    }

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
        btnToggleRaw.Content = raw ? "Таблица" : "Raw-редактор";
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
            ? "Показать конфиг, реально загруженный в Mihomo (секреты скрыты)."
            : "Доступно при запущенном managed-профиле (TUN/VPN).");
        ToolTip.SetTip(btnLoadedXray, xrayAvailable
            ? "Показать конфиг, реально загруженный в Xray (секреты скрыты)."
            : "Доступно при запущенном managed-профиле (TUN/VPN).");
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

    private async Task PickPathRuleAsync(bool folderMode)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var dialog = new V2FluxPickPathRuleWindow(folderMode);
        var confirmed = await dialog.ShowDialog<bool>(owner);
        if (!confirmed || dialog.ResultRule is not { } rule)
        {
            return;
        }

        if (_rawMode)
        {
            LoadFromText(GetRawText());
            SetRawMode(false);
        }

        var entry = new UserRuleEntry
        {
            Kind = UserRuleEntryKind.Rule,
            Rule = rule,
            Error = UserRulesDocument.Validate(rule),
        };
        _entries.Insert(0, entry);
        _search = string.Empty;
        txtSearch.Text = string.Empty;
        RebuildRows();
        if (_rows.Count > 0)
        {
            gridRules.SelectedItem = _rows[0];
            gridRules.ScrollIntoView(_rows[0], null);
        }
        ShowUndo($"Добавлено: {PickedPathRuleBuilder.ToLine(rule)}", () =>
        {
            _entries.Remove(entry);
            RebuildRows();
        });
    }

    private void AddNewRule()
    {
        if (_rawMode)
        {
            LoadFromText(GetRawText());
            SetRawMode(false);
        }
        var entry = new UserRuleEntry
        {
            Kind = UserRuleEntryKind.Rule,
            Rule = new UserRule("DOMAIN-SUFFIX", string.Empty, "DIRECT"),
        };
        entry.Error = UserRulesDocument.Validate(entry.Rule);
        _entries.Add(entry);
        _search = string.Empty;
        txtSearch.Text = string.Empty;
        RebuildRows();
        if (_rows.Count > 0)
        {
            gridRules.SelectedItem = _rows[^1];
            gridRules.ScrollIntoView(_rows[^1], null);
        }
        ShowUndo("Добавлена новая строка правила", () =>
        {
            _entries.Remove(entry);
            RebuildRows();
        });
    }

    private void DuplicateSelected()
    {
        if (gridRules.SelectedItem is not RuleRow selected || selected.Entry.Rule is not { } rule)
        {
            return;
        }
        var entry = new UserRuleEntry
        {
            Kind = selected.Entry.Kind,
            Rule = rule with { },
        };
        entry.Error = UserRulesDocument.Validate(entry.Rule);
        var index = _entries.IndexOf(selected.Entry);
        _entries.Insert(Math.Max(index + 1, 0), entry);
        RebuildRows();
        ShowUndo($"Продублировано: {PickedPathRuleBuilder.ToLine(rule)}", () =>
        {
            _entries.Remove(entry);
            RebuildRows();
        });
    }

    private void DeleteRow_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not RuleRow row)
        {
            return;
        }
        var index = _entries.IndexOf(row.Entry);
        if (index < 0)
        {
            return;
        }
        var removed = row.Entry;
        _entries.RemoveAt(index);
        _rows.Remove(row);
        UpdateStatus();

        var summary = removed.Rule is not null ? PickedPathRuleBuilder.ToLine(removed.Rule) : "строка";
        ShowUndo($"Удалено: {summary}", () =>
        {
            var insertAt = Math.Clamp(index, 0, _entries.Count);
            _entries.Insert(insertAt, removed);
            RebuildRows();
        });
    }

    private void MoveUpRow_Click(object? sender, RoutedEventArgs e) => MoveRow(sender, -1);

    private void MoveDownRow_Click(object? sender, RoutedEventArgs e) => MoveRow(sender, 1);

    private void MoveRow(object? sender, int delta)
    {
        if ((sender as Button)?.DataContext is not RuleRow row || _search.Length > 0)
        {
            return;
        }
        var visible = _rows.ToList();
        var index = visible.IndexOf(row);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= visible.Count)
        {
            return;
        }
        var entryIndex = _entries.IndexOf(row.Entry);
        var otherIndex = _entries.IndexOf(visible[target].Entry);
        if (entryIndex < 0 || otherIndex < 0)
        {
            return;
        }
        (_entries[entryIndex], _entries[otherIndex]) = (_entries[otherIndex], _entries[entryIndex]);
        RebuildRows();
        gridRules.SelectedItem = _rows.FirstOrDefault(x => ReferenceEquals(x.Entry, row.Entry));
    }

    private void ShowUndo(string message, Action undo)
    {
        _undoLastAction = undo;
        txtUndoMessage.Text = message;
        barUndo.IsVisible = true;
    }

    private void RunUndo()
    {
        var action = _undoLastAction;
        ClearUndo();
        action?.Invoke();
    }

    private void ClearUndo()
    {
        _undoLastAction = null;
        barUndo.IsVisible = false;
        txtUndoMessage.Text = string.Empty;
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
        txtRawStatus.Text = $"Активно {rules.Count(x => x.Enabled)} · off {rules.Count(x => !x.Enabled)}";
        txtRawErrorCount.Text = $"Ошибок: {errors}";
        var danger = ThemeBrush("V2FluxDangerBrush");
        var muted = ThemeBrush("V2FluxDimBrush");
        txtRawErrorCount.Foreground = errors > 0 ? danger : muted;
        var first = enabledErrors.Concat(invalid).OrderBy(x => x.LineNumber).FirstOrDefault();
        txtRawFirstError.Text = first is not null
            ? $"Строка {first.LineNumber}: {first.Error}"
            : "Ошибок нет · формат: TYPE,VALUE,POLICY[,no-resolve] · комментарии # или //";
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
        txtRawCaret.Text = $"Строка {caret.Line}, столбец {caret.Column}";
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

    private void LoadFromText(string text)
    {
        _entries.Clear();
        _entries.AddRange(UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName));
        RebuildRows();
    }

    private string SerializeDocument() => UserRulesDocument.Serialize(_entries);

    private void RebuildRows()
    {
        _rows.Clear();
        foreach (var row in _entries
                     .Where(entry => entry.Kind is UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule)
                     .Select(entry => new RuleRow(entry))
                     .Where(MatchesSearch))
        {
            _rows.Add(row);
        }
        UpdateStatus();
    }

    private bool MatchesSearch(RuleRow row)
    {
        if (_search.Length == 0)
        {
            return true;
        }
        return row.Type.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Value.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Policy.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Flags.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Error.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateStatus()
    {
        var rules = _entries.Where(x => x.Kind is UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule).ToList();
        var errors = rules.Count(x => x.Kind == UserRuleEntryKind.Rule && x.Error is not null)
            + _entries.Count(x => x.Kind == UserRuleEntryKind.Invalid);
        txtCount.Text = $"Активных: {rules.Count(x => x.Enabled)} / всего: {rules.Count}";
        txtErrors.Text = errors == 0 ? "Ошибок нет" : $"Ошибок: {errors}";
        txtErrors.Foreground = errors == 0 ? ThemeBrush("V2FluxMutedBrush") : ThemeBrush("V2FluxDangerBrush");
        if (errors == 0)
        {
            txtError.Text = string.Empty;
        }
    }

    private void RefreshRowErrors()
    {
        foreach (var row in _rows)
        {
            row.Revalidate();
        }
        UpdateStatus();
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
                Title = "Экспорт правил v2Flux",
                SuggestedFileName = _globalRules ? "v2flux-global-rules.txt" : "v2flux-rules.txt",
                FileTypeChoices = [new FilePickerFileType("Текстовый файл") { Patterns = ["*.txt"] }],
            });
            if (file is null)
            {
                return;
            }
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            await writer.WriteAsync(CurrentDocumentText());
            NoticeManager.Instance.SendMessageEx("Правила v2Flux экспортированы.");
        }
        catch (Exception ex)
        {
            txtError.Text = $"Не удалось экспортировать правила: {ex.GetType().Name}";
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
                Title = "Импорт правил v2Flux",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("Текстовый файл") { Patterns = ["*.txt"] }],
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
                var confirmed = await UI.ShowYesNo("Заменить текущий набор правил содержимым файла?");
                if (confirmed != ButtonResult.Yes)
                {
                    return;
                }
            }
            LoadFromText(content);
            SetRawText(SerializeDocument());
            ClearUndo();
            txtError.Text = "Правила импортированы. Проверьте таблицу и нажмите «Сохранить и применить».";
            NoticeManager.Instance.SendMessageEx("Правила v2Flux импортированы. Нажмите «Сохранить и применить».");
        }
        catch (Exception ex)
        {
            txtError.Text = $"Не удалось импортировать правила: {ex.GetType().Name}";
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
                    NoticeManager.Instance.SendMessageEx("Нет активного профиля. Активируйте v2Flux-профиль и повторите.");
                    return;
                }
                if (!host.IsV2Flux(activeProfile))
                {
                    NoticeManager.Instance.SendMessageEx("Активный профиль не является v2Flux managed-профилем. Предпросмотр Mihomo доступен только для v2Flux-профилей.");
                    return;
                }
                yaml = host.BuildPreviewMihomoConfig(
                    activeProfile,
                    userRulesText: _globalRules ? null : text,
                    globalRulesText: _globalRules ? text : null);
                if (yaml is null)
                {
                    NoticeManager.Instance.SendMessageEx("Не удалось построить предпросмотр: источник активного v2Flux-профиля не найден или не читается.");
                    return;
                }
                beforeStart = true;
            }
            var previewTitle = _globalRules
                ? "Предпросмотр: правила перед Global"
                : "Предпросмотр Mihomo-конфига";
            var subtitle = beforeStart
                ? "Предпросмотр до запуска активного v2Flux-профиля: порты и креды (bridge/protect/controller) – заглушки; секреты скрыты. Изменения ещё не применены."
                : "Текущий работающий план + правила редактора. Изменения ещё не применены – нажмите «Сохранить и применить».";
            await V2FluxConfigDialogs.ShowPreviewAsync(
                owner,
                previewTitle,
                yaml,
                subtitle,
                [
                    "Правила из Xray routing уже перенесены в Mihomo; счётчики и причины пропусков – в начале YAML.",
                    "Секреты (пароли, ключи, controller secret) в показе скрыты."
                ],
                V2FluxCodeKind.Yaml);
        }
        catch (Exception ex)
        {
            NoticeManager.Instance.SendMessageEx($"Не удалось открыть предпросмотр: {ex.GetType().Name}.");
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
            var entries = UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName);
            var enabledErrors = entries
                .Where(x => x.Kind == UserRuleEntryKind.Rule && x.Error is not null)
                .ToList();
            var invalid = entries.Where(x => x.Kind == UserRuleEntryKind.Invalid).ToList();
            if (enabledErrors.Count > 0 || invalid.Count > 0)
            {
                var first = enabledErrors.FirstOrDefault()?.Error ?? invalid.FirstOrDefault()?.Error;
                txtError.Text = $"Исправьте ошибки перед сохранением: {enabledErrors.Count + invalid.Count}. {first}";
                return;
            }

            var config = ConfigTextHandler.Config;
            config.V2FluxItem ??= new();
            if (_globalRules)
            {
                config.V2FluxItem.GlobalRulesText = text;
            }
            else
            {
                config.V2FluxItem.UserRulesText = text;
            }
            if (await ConfigTextHandler.SaveConfig() != 0)
            {
                txtError.Text = "Не удалось сохранить правила. Попробуйте ещё раз.";
                return;
            }

            var count = entries.Count(x => x.Kind == UserRuleEntryKind.Rule);
            LoadFromText(text);
            SetRawText(SerializeDocument());
            ClearUndo();

            var globalMode = string.Equals(config.V2FluxItem.RoutingMode, "global", StringComparison.OrdinalIgnoreCase);
            if (globalMode != _globalRules)
            {
                var target = _globalRules ? "Global" : "Rules";
                NoticeManager.Instance.SendMessageEx($"Правила сохранены ({count}). Они действуют только в режиме {target}.");
                return;
            }

            var hotReload = await V2FluxHost.Plan.TryHotReloadConfigAsync();
            if (hotReload.Success)
            {
                NoticeManager.Instance.SendMessageEx($"Mihomo подтвердил загрузку правил ({count}). Они действуют для новых соединений.");
            }
            else
            {
                NoticeManager.Instance.SendMessageEx($"Правила сохранены ({count}). Ядра перезапускаются…");
                StatusBarViewModel.Instance.ReloadRequested.Publish();
            }
        }
        catch (Exception ex)
        {
            txtError.Text = $"Ошибка сохранения: {ex.GetType().Name}";
        }
        finally
        {
            _saving = false;
            btnSave.IsEnabled = true;
        }
    }
}
