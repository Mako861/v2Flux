#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using V2Flux.Core;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxAddRuleWindow : Window
{
    private readonly IReadOnlyList<string> _ruleTypes = UserRuleTextParser.SupportedTypes
        .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
        .ToList();

    private readonly IReadOnlyList<string> _policies = ["DIRECT", "PROXY", "REJECT"];

    public UserRule? ResultRule { get; private set; }

    public V2FluxAddRuleWindow()
    {
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);

        cmbType.ItemsSource = _ruleTypes;
        var defaultTypeIndex = _ruleTypes.ToList().FindIndex(x => string.Equals(x, "DOMAIN-SUFFIX", StringComparison.OrdinalIgnoreCase));
        cmbType.SelectedIndex = defaultTypeIndex >= 0 ? defaultTypeIndex : 0;

        cmbPolicy.ItemsSource = _policies;
        cmbPolicy.SelectedIndex = 0;

        RefreshPlacementLabels();
        cmbPlacement.SelectedIndex = 0;
        UpdatePlacementDesc();

        cmbPlacement.SelectionChanged += (_, _) => UpdatePlacementDesc();
        cmbType.SelectionChanged += (_, _) => UpdateValidation();
        cmbPolicy.SelectionChanged += (_, _) => UpdateValidation();
        txtValue.TextChanged += (_, _) => UpdateValidation();
        btnCancel.Click += (_, _) => Close(false);
        btnConfirm.Click += BtnConfirm_Click;

        Loc.Watch(this, () =>
        {
            RefreshPlacementLabels();
            UpdatePlacementDesc();
            UpdateValidation();
        });

        UpdateValidation();
    }

    private void RefreshPlacementLabels()
    {
        var selected = cmbPlacement.SelectedIndex >= 0 ? cmbPlacement.SelectedIndex : 0;
        cmbPlacement.ItemsSource = new[]
        {
            Loc.Get("V2F_PlacementTop"),
            Loc.Get("V2F_PlacementBottom")
        };
        cmbPlacement.SelectedIndex = Math.Clamp(selected, 0, 1);
    }

    private void UpdatePlacementDesc()
    {
        txtPlacementDesc.Text = cmbPlacement.SelectedIndex == 1
            ? Loc.Get("V2F_PlacementBottomDesc")
            : Loc.Get("V2F_PlacementTopDesc");
    }

    private UserRule BuildCandidate()
    {
        var placement = cmbPlacement.SelectedIndex == 1 ? UserRulePlacement.Bottom : UserRulePlacement.Top;
        var type = cmbType.SelectedItem as string ?? "DOMAIN-SUFFIX";
        var value = txtValue.Text?.Trim() ?? string.Empty;
        var policy = cmbPolicy.SelectedItem as string ?? "DIRECT";
        var enabled = chkEnabled.IsChecked != false;
        return new UserRule(type, value, policy, Enabled: enabled, Placement: placement);
    }

    private void UpdateValidation()
    {
        var rule = BuildCandidate();
        var error = UserRulesDocument.Validate(rule);
        if (string.IsNullOrWhiteSpace(rule.Value))
        {
            txtValidationError.IsVisible = false;
            txtValidationError.Text = string.Empty;
            btnConfirm.IsEnabled = false;
            return;
        }
        txtValidationError.IsVisible = error is not null;
        txtValidationError.Text = error ?? string.Empty;
        btnConfirm.IsEnabled = error is null;
    }

    private void BtnConfirm_Click(object? sender, RoutedEventArgs e)
    {
        var rule = BuildCandidate();
        var error = UserRulesDocument.Validate(rule);
        if (error is not null)
        {
            txtValidationError.Text = error;
            txtValidationError.IsVisible = true;
            btnConfirm.IsEnabled = false;
            return;
        }
        ResultRule = rule;
        Close(true);
    }
}
