#nullable enable
using Avalonia.Controls;
using Avalonia.Input;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

public sealed record ProfileRuleRow(
    string OrderText,
    string Section,
    string Type,
    string Value,
    string Policy,
    string Flags,
    bool IsMarker,
    bool IsGuardGroupHeader = false);

public partial class V2FluxProfileRulesWindow : Window
{
    private readonly ActiveProfileRulesSnapshot? _snapshot;
    private readonly IReadOnlyList<ProfileRuleRow> _allRows;
    private List<ProfileRuleRow> _visibleRows = [];

    // Avalonia XAML loader requires a public parameterless constructor.
    public V2FluxProfileRulesWindow() : this(null)
    {
    }

    public V2FluxProfileRulesWindow(ActiveProfileRulesSnapshot? snapshot)
    {
        _snapshot = snapshot;
        _allRows = snapshot?.Rules
            .Select(r => new ProfileRuleRow(
                r.IsMarker ? "–" : r.Order.ToString(),
                r.Section,
                r.Type,
                r.Value,
                r.Policy,
                r.Flags,
                r.IsMarker))
            .ToList() ?? [];

        InitializeComponent();
        V2FluxWindowChrome.Apply(this);

        RefreshPolicyChoices();
        cmbPolicyFilter.SelectedIndex = 0;

        txtSearch.TextChanged += (_, _) => ApplyFilter();
        cmbPolicyFilter.SelectionChanged += (_, _) => ApplyFilter();
        btnAutofitProfileRules.Click += (_, _) => V2FluxGridUtils.AutofitColumns(gridProfileRules);
        btnCopyRules.Click += BtnCopyRules_Click;
        btnClose.Click += (_, _) => Close();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };

        Loc.Watch(this, () =>
        {
            RefreshPolicyChoices();
            ApplyHeader();
            ApplyFilter();
        });

        ApplyHeader();
        ApplyFilter();
    }

    private void RefreshPolicyChoices()
    {
        var selected = cmbPolicyFilter.SelectedIndex >= 0 ? cmbPolicyFilter.SelectedIndex : 0;
        cmbPolicyFilter.ItemsSource = new[]
        {
            Loc.Get("V2F_PolicyFilterAll"),
            "PROXY",
            "DIRECT",
            "REJECT",
            Loc.Get("V2F_PolicyFilterMarkers")
        };
        cmbPolicyFilter.SelectedIndex = Math.Clamp(selected, 0, 4);
    }

    private void ApplyHeader()
    {
        if (_snapshot is null)
        {
            txtProfileBadge.Text = "–";
            txtSummary.Text = Loc.Get("V2F_ActiveProfileRulesEmpty");
            brdNotes.IsVisible = false;
            txtNotes.Text = string.Empty;
            return;
        }

        var origin = _snapshot.FromRunningPlan
            ? Loc.Get("V2F_ActiveProfileRulesRunning")
            : Loc.Get("V2F_ActiveProfileRulesPreview");
        txtProfileBadge.Text = $"{_snapshot.ProfileName} • {origin}";

        var ruleCount = _snapshot.Rules.Count(r => !r.IsMarker);
        txtSummary.Text = Loc.Format(
            "V2F_ActiveProfileRulesSummary",
            ruleCount,
            _snapshot.Skipped.Count,
            _snapshot.Warnings.Count);

        var notes = new List<string>();
        foreach (var s in _snapshot.Skipped)
        {
            notes.Add($"Skip: {s}");
        }
        foreach (var w in _snapshot.Warnings)
        {
            notes.Add($"Warning: {w}");
        }
        txtNotes.Text = string.Join('\n', notes);
        brdNotes.IsVisible = notes.Count > 0;
    }

    private void ApplyFilter()
    {
        var query = txtSearch.Text?.Trim() ?? string.Empty;
        var filterIndex = cmbPolicyFilter.SelectedIndex;

        IEnumerable<ProfileRuleRow> items = _allRows;
        items = filterIndex switch
        {
            1 => items.Where(r => !r.IsMarker && string.Equals(r.Policy, "PROXY", StringComparison.OrdinalIgnoreCase)),
            2 => items.Where(r => !r.IsMarker && string.Equals(r.Policy, "DIRECT", StringComparison.OrdinalIgnoreCase)),
            3 => items.Where(r => !r.IsMarker && string.Equals(r.Policy, "REJECT", StringComparison.OrdinalIgnoreCase)),
            4 => items.Where(r => r.IsMarker),
            _ => items
        };

        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(r =>
                r.Section.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Type.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Value.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Policy.Contains(query, StringComparison.OrdinalIgnoreCase)
                || r.Flags.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        _visibleRows = items.ToList();
        gridProfileRules.ItemsSource = _visibleRows;
        txtFilteredCount.Text = Loc.Format("V2F_ActiveProfileRulesShown", _visibleRows.Count, _allRows.Count);
        btnCopyRules.IsEnabled = _visibleRows.Count > 0;
    }

    private void BtnCopyRules_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_visibleRows.Count == 0)
        {
            return;
        }
        var lines = _visibleRows.Select(r =>
        {
            if (r.IsMarker)
            {
                return $"# {r.Value}";
            }
            var suffix = string.IsNullOrEmpty(r.Flags) ? string.Empty : $",{r.Flags}";
            return $"{r.Type},{r.Value},{r.Policy}{suffix}";
        });
        await AvaUtils.SetClipboardData(this, string.Join(Environment.NewLine, lines));
        NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_CopiedRulesList", _visibleRows.Count));
    });
}
