#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Guard;
using V2Flux.Integration;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxRulesView : ReactiveUserControl<MainWindowViewModel>
{
    private readonly V2FluxRulesState _rules = new();
    private RuleDraft Draft => _rules.Draft;
    private List<UserRuleEntry> _entries => Draft.Entries;
    private ObservableCollection<RuleRow> _rows => _rules.Rows;
    private bool _globalRules => _rules.Global;
    private bool _rawMode => Draft.Raw;
    private bool _saving;
    private string _bannerErrorText = string.Empty;
    private bool _forceShowV2Flux;
    private bool _forceShowV2RayN;
    private bool _updatingRoutingCombo;
    private readonly DispatcherTimer _rawTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

    public bool HasUnsavedChanges => _saving || _rules.HasUnsavedChanges;

    public IReadOnlyList<string> RuleTypes { get; } = UserRuleTextParser.SupportedTypes
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public IReadOnlyList<string> Policies { get; } = ["DIRECT", "PROXY", "REJECT"];

    public ObservableCollection<string> PlacementChoices { get; } = [];

    private void RefreshPlacementChoices()
    {
        var top = Loc.Get("V2F_PlacementTop");
        var bottom = Loc.Get("V2F_PlacementBottom");
        if (PlacementChoices.Count == 2)
        {
            if (PlacementChoices[0] != top) PlacementChoices[0] = top;
            if (PlacementChoices[1] != bottom) PlacementChoices[1] = bottom;
            return;
        }
        PlacementChoices.Clear();
        PlacementChoices.Add(top);
        PlacementChoices.Add(bottom);
    }

    public V2FluxRulesView()
    {
        InitializeComponent();

        _rawTimer.Tick += (_, _) => RefreshRawStatus();
        txtRawEditor.Document = Draft.Document;
        RefreshPlacementChoices();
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
        InitActiveRulesSubPage();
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

        btnAddRule.Click += (_, _) => V2FluxUiAction.Dispatch(() => OpenAddRuleDialogAsync());
        btnViewGuardRules.Click += (_, _) => V2FluxUiAction.Dispatch(ShowMandatoryGuardDialogAsync);
        RefreshMandatoryGuardBanner();
        btnRulesHelp.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await new V2FluxDocWindow(Loc.Get("V2F_RulesHelpTitle"), Loc.Get("V2F_RulesHelpBody")).ShowDialog(owner);
            }
        });
        btnPickRunningProcess.Click += (_, _) => V2FluxUiAction.Dispatch(() => OpenPickProcessDialogAsync());
        btnPickApp.Click += (_, _) => V2FluxUiAction.Dispatch(() => PickPathRuleAsync(folderMode: false));
        btnPickFolder.Click += (_, _) => V2FluxUiAction.Dispatch(() => PickPathRuleAsync(folderMode: true));
        btnDuplicate.Click += (_, _) => DuplicateSelected();
        btnAutofitRules.Click += (_, _) => V2FluxGridUtils.AutofitColumns(gridRules);
        btnUndoLast.Click += (_, _) => RunUndo();
        btnImportRules.Click += (_, _) => V2FluxUiAction.Dispatch(() => ImportRulesAsync());
        btnExportRules.Click += (_, _) => V2FluxUiAction.Dispatch(() => ExportRulesAsync());

        btnPreview.Click += BtnPreview_Click;
        btnLoadedMihomo.Click += (_, _) => V2FluxUiAction.Dispatch(() => ShowLoadedConfigAsync(mihomo: true));
        btnLoadedXray.Click += (_, _) => V2FluxUiAction.Dispatch(() => ShowLoadedConfigAsync(mihomo: false));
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
            V2FluxUiAction.Dispatch(RefreshClassicRoutingComboAsync);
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
            if (!StatusBarViewModel.Instance.IsV2FluxRoutingMode)
            {
                if (!ReferenceEquals(StatusBarViewModel.Instance.SelectedRouting, item))
                {
                    StatusBarViewModel.Instance.SelectedRouting = item;
                }
                return;
            }
            V2FluxUiAction.Dispatch(() => SaveClassicDefaultRoutingAsync(item));
        };

        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            _rules.Search = txtSearch.Text?.Trim() ?? string.Empty;
            RebuildRows();
        };
        txtSearch.TextChanged += (_, _) =>
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        gridRules.SelectionChanged += (_, _) => UpdateDuplicateButton();
        gridRules.CellEditEnded += (_, _) => UpdateStatus();

        ReloadCurrentRuleSet();
        UpdateLoadedButtons();
        RefreshRawCaret();

        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;

        Loc.Watch(this, () =>
        {
            RefreshMandatoryGuardBanner();
            RefreshPlacementChoices();
            RefreshActiveRulesPolicyChoices();
            btnToggleRaw.Content = Loc.Get(_rawMode ? "V2F_Table" : "V2F_S128");
            UpdateDynamicModeVisibility();
            UpdateLoadedButtons();
            RefreshRowErrors();
            RefreshRawStatus();
            RefreshRawCaret();
            RefreshActiveRulesIfVisible();
        });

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
                .Subscribe(_ => V2FluxUiAction.Dispatch(RefreshClassicRoutingComboAsync))
                .DisposeWith(disposables);

            V2FluxUiAction.Dispatch(RefreshClassicRoutingComboAsync);
            UpdateDynamicModeVisibility();
            UpdateLoadedButtons();
        });
    }

    private async Task RefreshClassicRoutingComboAsync()
    {
        var items = (await ConfigDbQuery.RoutingItems() ?? [])
            .Where(x => x.Id is null || !x.Id.StartsWith("v2flux:", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var active = items.FirstOrDefault(x => x.IsActive == true) ?? items.FirstOrDefault();
        _updatingRoutingCombo = true;
        try
        {
            cmbV2RayNRouting.ItemsSource = items;
            cmbV2RayNRouting.SelectedItem = active;
        }
        finally
        {
            _updatingRoutingCombo = false;
        }
    }

    private async Task SaveClassicDefaultRoutingAsync(RoutingItem item)
    {
        if (await ConfigDbHandler.SetDefaultRouting(item) == 0)
        {
            await RefreshClassicRoutingComboAsync();
        }
    }

    private void UpdateDynamicModeVisibility()
    {
        var isV2Flux = StatusBarViewModel.Instance.IsV2FluxRoutingMode;
        var showClassic = _forceShowV2RayN || (!isV2Flux && !_forceShowV2Flux);
        var showV2Flux = _forceShowV2Flux || (isV2Flux && !_forceShowV2RayN);

        btnEngineV2Flux.Classes.Set("active", showV2Flux && !showClassic);
        btnEngineV2RayN.Classes.Set("active", showClassic);
        txtRulesKicker.Text = isV2Flux ? Loc.Get("V2F_S108") : Loc.Get("V2F_ClassicRules");
        txtRulesActiveBadge.Text = isV2Flux ? Loc.Get("V2F_S112") : Loc.Get("V2F_ClassicProfile");

        panelV2RayNRouting.IsVisible = showClassic;
        panelV2FluxEditor.IsVisible = showV2Flux;
        btnToggleV2FluxEditor.Content = _forceShowV2Flux
            ? Loc.Get("V2F_HideRules")
            : Loc.Get("V2F_S116");
        Grid.SetRow(panelV2FluxEditor, showClassic ? 3 : 2);
        Grid.SetRowSpan(panelV2FluxEditor, showClassic ? 1 : 2);
    }

    private Action? _closeDialog;

    internal void ConfigureDialog(bool globalRules, Action close)
    {
        _closeDialog = close;
        _forceShowV2Flux = true;
        btnEngineV2RayN.IsVisible = false;
        btnSetGlobal.IsVisible = globalRules;
        btnSetRules.IsVisible = !globalRules;
        btnSetActiveRules.IsVisible = false;
        SwitchRuleSet(globalRules);
        UpdateDynamicModeVisibility();
    }

    private void SwitchRuleSet(bool globalRules)
    {
        if (_globalRules == globalRules)
        {
            if (_showingActiveRules)
            {
                ShowActiveRulesSubPage(false);
            }
            btnSetRules.Classes.Set("active", !_globalRules);
            btnSetGlobal.Classes.Set("active", _globalRules);
            return;
        }
        _rawTimer.Stop();
        _rules.Global = globalRules;
        txtRawEditor.Document = Draft.Document;
        if (_showingActiveRules)
        {
            ShowActiveRulesSubPage(false);
        }
        btnSetRules.Classes.Set("active", !_globalRules);
        btnSetGlobal.Classes.Set("active", _globalRules);
        ShowEditorMode();
        RebuildRows();
        RefreshUndo();
        SetBannerError(string.Empty);
        SyncDraft();
        RefreshRawStatus();
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        GuardRegistry.Default.Changed -= OnGuardRegistryChanged;
        GuardRegistry.Default.Changed += OnGuardRegistryChanged;
        RuleSaveService.Instance.RulesSaved -= OnExternalRulesSaved;
        RuleSaveService.Instance.RulesSaved += OnExternalRulesSaved;

        RefreshMandatoryGuardBanner();
        SyncDraft();
        SubscribeRows();
        RefreshRawStatus();
        UpdateLoadedButtons();
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _rawTimer.Stop();
        _searchTimer.Stop();
        UnsubscribeRows();
        GuardRegistry.Default.Changed -= OnGuardRegistryChanged;
        RuleSaveService.Instance.RulesSaved -= OnExternalRulesSaved;
    }

    private void OnExternalRulesSaved(bool globalRules)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_saving && _globalRules == globalRules && TopLevel.GetTopLevel(this) is not null)
            {
                SyncDraft();
                UpdateLoadedButtons();
            }
            RefreshActiveRulesIfVisible();
        });
    }

    private static string Persisted(bool globalRules)
    {
        var settings = ConfigTextHandler.Config.V2FluxItem;
        return (globalRules ? settings?.GlobalRulesText : settings?.UserRulesText) ?? string.Empty;
    }

    private void SetBannerError(string text)
    {
        _bannerErrorText = text ?? string.Empty;
        txtError.Text = _bannerErrorText;
    }

    private void SyncDraft(bool preserveError = false)
    {
        var persisted = Persisted(_globalRules);
        if (Draft.ShouldReload(persisted))
            ReloadCurrentRuleSet();
        else if (Draft.Baseline != persisted && (!preserveError || string.IsNullOrEmpty(_bannerErrorText)))
            SetBannerError(Loc.Get("V2F_RulesConflict"));
    }

    private void ReloadCurrentRuleSet()
    {
        Draft.Reset(Persisted(_globalRules));
        RebuildRows();
        ClearUndo();
        SetBannerError(string.Empty);
        RefreshRawStatus();
    }

    private async Task<RuleSaveResult> SaveDraftAsync(string text, bool globalRules)
    {
        var draft = Draft;
        var expected = Persisted(globalRules);
        if (expected != draft.Baseline && expected != text &&
            await UI.ShowYesNo(Loc.Get("V2F_RulesConflict")) != ButtonResult.Yes)
            return new(RuleSaveOutcome.Conflict);

        var result = await RuleSaveService.Instance.SaveAsync(text, globalRules,
            () => Persisted(globalRules) == expected);
        if (result.Outcome is not (RuleSaveOutcome.Invalid or RuleSaveOutcome.WriteFailed or RuleSaveOutcome.Conflict))
        {
            var persisted = Persisted(globalRules);
            draft.Baseline = persisted;
            draft.CleanText = persisted;
        }
        return result;
    }

    private void LoadFromText(string text)
    {
        ClearUndo();
        _entries.Clear();
        _entries.AddRange(UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName));
        RebuildRows();
    }

    private string SerializeDocument() => UserRulesDocument.Serialize(_entries);

    private void OnGuardRegistryChanged() => Dispatcher.UIThread.Post(RefreshMandatoryGuardBanner);

    private void RefreshMandatoryGuardBanner()
    {
        var count = GuardRegistry.Default.GetSnapshot().Rules.Count;
        txtGuardLockedSummary.Text = Loc.Format("V2F_GuardLockedSummary", count);
    }

    private async Task ShowMandatoryGuardDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var snapshot = GuardRegistry.Default.GetSnapshot();
        var sb = new StringBuilder();
        foreach (var group in snapshot.Rules.GroupBy(r => (r.Action, r.Category)))
        {
            sb.AppendLine($"## {group.Key.Action} – {group.Key.Category} ({group.Count()})");
            foreach (var r in group)
            {
                sb.AppendLine($"- {r.Kind}: {r.Pattern}");
            }
            sb.AppendLine();
        }
        await new V2FluxDocWindow(Loc.Get("V2F_GuardLockedTitle"), sb.ToString()).ShowDialog(owner);
    }
}
