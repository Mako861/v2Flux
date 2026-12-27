using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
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

    public ObservableCollection<string> PlacementChoices { get; } = [];

    private void RefreshPlacementChoices()
    {
        var top = Loc.Get("V2F_PlacementTop");
        var bottom = Loc.Get("V2F_PlacementBottom");
        if (PlacementChoices.Count == 2 && PlacementChoices[0] == top && PlacementChoices[1] == bottom)
        {
            return;
        }
        PlacementChoices.Clear();
        PlacementChoices.Add(top);
        PlacementChoices.Add(bottom);
    }

    public V2FluxRulesView()
    {
        InitializeComponent();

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

        btnAddRule.Click += async (_, _) => await OpenAddRuleDialogAsync();
        btnRulesHelp.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await new V2FluxDocWindow(Loc.Get("V2F_RulesHelpTitle"), Loc.Get("V2F_RulesHelpBody")).ShowDialog(owner);
            }
        };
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
        gridRules.SelectionChanged += (_, _) => UpdateDuplicateButton();

        ReloadCurrentRuleSet();
        UpdateLoadedButtons();
        RefreshRawCaret();

        Loc.Watch(this, () =>
        {
            RefreshPlacementChoices();
            btnToggleRaw.Content = Loc.Get(_rawMode ? "V2F_Table" : "V2F_S128");
            UpdateDynamicModeVisibility();
            UpdateLoadedButtons();
            RefreshRowErrors();
            RefreshRawStatus();
            RefreshRawCaret();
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

    private void LoadFromText(string text)
    {
        _entries.Clear();
        _entries.AddRange(UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName));
        RebuildRows();
    }

    private string SerializeDocument() => UserRulesDocument.Serialize(_entries);

}
