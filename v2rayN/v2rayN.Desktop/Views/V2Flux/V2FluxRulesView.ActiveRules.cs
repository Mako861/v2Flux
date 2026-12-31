#nullable enable
using Avalonia.Threading;
using Avalonia.VisualTree;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxRulesView
{
    private const string MandatoryGuardSection = "v2Flux mandatory guard rules";

    private bool _showingActiveRules;
    private bool _guardRulesExpanded;
    private ActiveProfileRulesSnapshot? _activeSnapshot;
    private IReadOnlyList<ProfileRuleRow> _activeAllRows = [];
    private List<ProfileRuleRow> _activeVisibleRows = [];

    private void InitActiveRulesSubPage()
    {
        btnSetActiveRules.Click += (_, _) => ShowActiveRulesSubPage(true);
        txtActiveRulesSearch.TextChanged += (_, _) => ApplyActiveRulesFilter();
        cmbActiveRulesPolicy.SelectionChanged += (_, _) => ApplyActiveRulesFilter();
        btnRefreshActiveRules.Click += (_, _) => V2FluxUiAction.Dispatch(RefreshActiveRulesSubPageAsync);
        btnAutofitActiveRules.Click += (_, _) => V2FluxGridUtils.AutofitColumns(gridActiveRules);
        btnCopyActiveRules.Click += (_, _) => V2FluxUiAction.Dispatch(CopyActiveRulesAsync);
        gridActiveRules.Tapped += OnActiveRulesGridTapped;
        RefreshActiveRulesPolicyChoices();
    }

    private void OnActiveRulesGridTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<DataGridCell>() is null)
        {
            return;
        }
        if (gridActiveRules.SelectedItem is ProfileRuleRow { IsGuardGroupHeader: true })
        {
            ToggleGuardRulesGroup();
        }
    }

    internal void ToggleGuardRulesGroup()
    {
        _guardRulesExpanded = !_guardRulesExpanded;
        ApplyActiveRulesFilter();
    }

    private void RefreshActiveRulesPolicyChoices()
    {
        var selected = cmbActiveRulesPolicy.SelectedIndex >= 0 ? cmbActiveRulesPolicy.SelectedIndex : 0;
        cmbActiveRulesPolicy.ItemsSource = new[]
        {
            Loc.Get("V2F_PolicyFilterAll"),
            "PROXY",
            "DIRECT",
            "REJECT"
        };
        cmbActiveRulesPolicy.SelectedIndex = Math.Clamp(selected, 0, 3);
    }

    private void ShowActiveRulesSubPage(bool show)
    {
        _showingActiveRules = show;
        btnSetRules.Classes.Set("active", !show && !_globalRules);
        btnSetGlobal.Classes.Set("active", !show && _globalRules);
        btnSetActiveRules.Classes.Set("active", show);

        rowEditorToolbar.IsVisible = !show;
        panelRulesBanners.IsVisible = !show;
        panelEditorContent.IsVisible = !show;
        rowEditorFooter.IsVisible = !show;
        btnToggleRaw.IsVisible = !show;
        if (show)
        {
            barUndo.IsVisible = false;
            _rawTimer.Stop();
        }
        else
        {
            RefreshUndo();
            ShowEditorMode();
        }

        panelActiveRules.IsVisible = show;
        if (show)
        {
            V2FluxUiAction.Dispatch(RefreshActiveRulesSubPageAsync);
        }
    }

    private long _activeRulesGeneration;

    private async Task RefreshActiveRulesSubPageAsync()
    {
        var generation = Interlocked.Increment(ref _activeRulesGeneration);
        if (!V2FluxHost.Current.IsEnabled)
        {
            DisplayActiveRules(null);
            return;
        }
        var profile = await ConfigTextHandler.GetDefaultServer();
        if (!_showingActiveRules || generation != Volatile.Read(ref _activeRulesGeneration))
        {
            return;
        }

        var snapshot = await Task.Run(() => V2FluxHost.ConfigView.GetActiveProfileRules(profile));
        if (!_showingActiveRules || generation != Volatile.Read(ref _activeRulesGeneration))
        {
            return;
        }

        DisplayActiveRules(snapshot);
    }

    internal void DisplayActiveRules(ActiveProfileRulesSnapshot? snapshot)
    {
        _activeSnapshot = snapshot;
        _activeAllRows = _activeSnapshot?.Rules
            .Select(r => new ProfileRuleRow(
                r.IsMarker ? "–" : r.Order.ToString(),
                r.Section,
                r.Type,
                r.Value,
                r.Policy,
                r.Flags,
                r.IsMarker))
            .ToList() ?? [];

        if (_activeSnapshot is null)
        {
            txtActiveRulesBadge.Text = "–";
            txtActiveRulesSummary.Text = Loc.Get("V2F_ActiveProfileRulesEmpty");
            txtActiveRulesEmpty.IsVisible = true;
            gridActiveRules.IsVisible = false;
            txtActiveRulesCount.Text = string.Empty;
            _activeVisibleRows = [];
            gridActiveRules.ItemsSource = _activeVisibleRows;
            return;
        }

        var origin = _activeSnapshot.FromRunningPlan
            ? Loc.Get("V2F_ActiveProfileRulesRunning")
            : Loc.Get("V2F_ActiveProfileRulesPreview");
        txtActiveRulesBadge.Text = $"{_activeSnapshot.ProfileName} • {origin}";

        var ruleCount = _activeSnapshot.Rules.Count(r => !r.IsMarker);
        txtActiveRulesSummary.Text = Loc.Format(
            "V2F_ActiveProfileRulesSummary",
            ruleCount,
            _activeSnapshot.Skipped.Count,
            _activeSnapshot.Warnings.Count);

        txtActiveRulesEmpty.IsVisible = false;
        gridActiveRules.IsVisible = true;
        ApplyActiveRulesFilter();
    }

    private void ApplyActiveRulesFilter()
    {
        var query = txtActiveRulesSearch.Text?.Trim() ?? string.Empty;
        var policyIdx = cmbActiveRulesPolicy.SelectedIndex;

        var filtered = _activeAllRows.Where(row =>
        {
            var policyOk = policyIdx switch
            {
                1 => string.Equals(row.Policy, "PROXY", StringComparison.OrdinalIgnoreCase),
                2 => string.Equals(row.Policy, "DIRECT", StringComparison.OrdinalIgnoreCase),
                3 => string.Equals(row.Policy, "REJECT", StringComparison.OrdinalIgnoreCase),
                _ => true
            };
            if (!policyOk)
            {
                return false;
            }
            if (query.Length == 0)
            {
                return true;
            }
            return row.Section.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Type.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Value.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Policy.Contains(query, StringComparison.OrdinalIgnoreCase)
                || row.Flags.Contains(query, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        _activeVisibleRows = filtered;

        var guardRows = filtered
            .Where(r => string.Equals(r.Section, MandatoryGuardSection, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var displayRows = new List<ProfileRuleRow>(filtered.Count);
        var expanded = _guardRulesExpanded || query.Length > 0;
        var guardHeaderInserted = false;
        var guardPolicyLabel = BuildGuardGroupPolicyLabel(guardRows);
        foreach (var row in filtered)
        {
            if (string.Equals(row.Section, MandatoryGuardSection, StringComparison.OrdinalIgnoreCase))
            {
                if (!guardHeaderInserted)
                {
                    guardHeaderInserted = true;
                    var detailText = query.Length > 0
                        ? guardRows.Count.ToString()
                        : Loc.Format(expanded ? "V2F_GuardActiveGroupCollapse" : "V2F_GuardActiveGroupExpand", guardRows.Count);
                    displayRows.Add(new ProfileRuleRow(
                        expanded ? "▾" : "▸",
                        Loc.Get("V2F_GuardActiveGroupSection"),
                        "GUARD",
                        detailText,
                        guardPolicyLabel,
                        string.Empty,
                        IsMarker: true,
                        IsGuardGroupHeader: true));
                    if (expanded)
                    {
                        displayRows.AddRange(guardRows);
                    }
                }
                continue;
            }
            displayRows.Add(row);
        }

        gridActiveRules.ItemsSource = displayRows;
        txtActiveRulesCount.Text = Loc.Format("V2F_ActiveProfileRulesShown", filtered.Count, _activeAllRows.Count);
    }

    internal static string BuildGuardGroupPolicyLabel(IReadOnlyList<ProfileRuleRow> guardRows)
    {
        var hasReject = guardRows.Any(r => string.Equals(r.Policy, "REJECT", StringComparison.OrdinalIgnoreCase));
        var hasDirect = guardRows.Any(r => string.Equals(r.Policy, "DIRECT", StringComparison.OrdinalIgnoreCase));
        return (hasReject, hasDirect) switch
        {
            (true, true) => "REJECT / DIRECT",
            (true, false) => "REJECT",
            (false, true) => "DIRECT",
            _ => string.Empty
        };
    }

    internal string ActiveRulesClipboardText()
    {
        var lines = _activeVisibleRows.Select(r =>
        {
            var core = string.IsNullOrEmpty(r.Value) ? $"{r.Type},{r.Policy}" : $"{r.Type},{r.Value},{r.Policy}";
            if (!string.IsNullOrEmpty(r.Flags))
            {
                core += $",{r.Flags}";
            }
            return $"{r.OrderText}. {core}";
        });
        return string.Join(Environment.NewLine, lines);
    }

    private async Task CopyActiveRulesAsync()
    {
        if (_activeVisibleRows.Count == 0) return;
        await AvaUtils.SetClipboardData(this, ActiveRulesClipboardText());
        NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_CopiedRulesList", _activeVisibleRows.Count));
    }

    private void RefreshActiveRulesIfVisible()
    {
        if (_showingActiveRules)
        {
            Dispatcher.UIThread.Post(() => V2FluxUiAction.Dispatch(RefreshActiveRulesSubPageAsync));
        }
    }
}
