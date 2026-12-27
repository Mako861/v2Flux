using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Threading;
using ServiceLib.V2Flux;
using V2Flux.Core;
using V2Flux.Integration;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxRulesView
{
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

        AddRule(rule);
    }

    private async Task OpenPickProcessDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var dialog = new V2FluxPickProcessWindow(AddAndSaveProcessRuleAsync);
        await dialog.ShowDialog(owner);
    }

    private async Task<(bool Added, string Message)> AddAndSaveProcessRuleAsync(UserRule rule)
    {
        if (_rawMode)
        {
            LoadFromText(GetRawText());
            SetRawMode(false);
        }

        if (!V2FluxProcessRuleActions.TryInsertRule(_entries, rule, out var line, out var duplicateMessage, out var insertedEntry)
            || insertedEntry is null)
        {
            return (false, duplicateMessage!);
        }

        _search = string.Empty;
        txtSearch.Text = string.Empty;
        RebuildRows();

        var newRow = _rows.FirstOrDefault(x => ReferenceEquals(x.Entry, insertedEntry));
        if (newRow is not null)
        {
            gridRules.SelectedItem = newRow;
            gridRules.ScrollIntoView(newRow, null);
            Dispatcher.UIThread.Post(() =>
            {
                gridRules.SelectedItem = newRow;
                gridRules.ScrollIntoView(newRow, null);
            }, DispatcherPriority.Loaded);
        }

        var serialized = SerializeDocument();
        var globalRules = _globalRules;
        _saving = true;
        btnSave.IsEnabled = false;
        try
        {
            var result = await SaveDraftAsync(serialized, globalRules);
            if (result.Outcome is RuleSaveOutcome.Applied or RuleSaveOutcome.Unconfirmed or RuleSaveOutcome.RestartRequired or RuleSaveOutcome.Inactive or RuleSaveOutcome.ApplyFailed)
            {

                SetRawText(serialized);
                ClearUndo();
                UpdateLoadedButtons();
            }
            else if (result.Outcome is RuleSaveOutcome.WriteFailed or RuleSaveOutcome.Conflict)
            {
                _entries.Remove(insertedEntry);
                RebuildRows();
            }
            if (result.Outcome == RuleSaveOutcome.Conflict)
                return (false, Loc.Get("V2F_RulesConflict"));
            return V2FluxProcessRuleActions.FormatSaveOutcome(result, line, globalRules);
        }
        finally
        {
            _saving = false;
            btnSave.IsEnabled = true;
        }
    }

    private async Task OpenAddRuleDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var dialog = new V2FluxAddRuleWindow();
        var confirmed = await dialog.ShowDialog<bool>(owner);
        if (!confirmed || dialog.ResultRule is not { } rule)
        {
            return;
        }
        AddRule(rule);
    }

    internal void AddNewRule(UserRulePlacement placement)
        => AddRule(new UserRule("DOMAIN-SUFFIX", string.Empty, "DIRECT", Placement: placement));

    private void AddRule(UserRule rule)
    {
        if (_rawMode)
        {
            LoadFromText(GetRawText());
            SetRawMode(false);
        }
        var entry = new UserRuleEntry
        {
            Kind = rule.Enabled ? UserRuleEntryKind.Rule : UserRuleEntryKind.DisabledRule,
            Rule = rule,
        };
        entry.Error = UserRulesDocument.Validate(entry.Rule);
        if (rule.Placement == UserRulePlacement.Top)
        {
            var lastTopIndex = _entries.FindLastIndex(e =>
                e.Rule is not null && e.Rule.Placement == UserRulePlacement.Top);
            _entries.Insert(lastTopIndex >= 0 ? lastTopIndex + 1 : 0, entry);
        }
        else
        {
            _entries.Add(entry);
        }
        _search = string.Empty;
        txtSearch.Text = string.Empty;
        RebuildRows();
        var newRow = _rows.FirstOrDefault(x => ReferenceEquals(x.Entry, entry));
        if (newRow is not null)
        {
            gridRules.SelectedItem = newRow;
            gridRules.ScrollIntoView(newRow, null);
            Dispatcher.UIThread.Post(() =>
            {
                gridRules.SelectedItem = newRow;
                gridRules.ScrollIntoView(newRow, null);
            }, DispatcherPriority.Loaded);
        }
        ShowUndo(Loc.Get("V2F_NewRule"), () =>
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
        ShowUndo(Loc.Format("V2F_Duplicated", PickedPathRuleBuilder.ToLine(rule)), () =>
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

        var summary = removed.Rule is not null ? PickedPathRuleBuilder.ToLine(removed.Rule) : Loc.Get("V2F_Row");
        ShowUndo(Loc.Format("V2F_Removed", summary), () =>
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
        Draft.Undo.Push((message, undo));
        RefreshUndo();
    }

    private void RefreshUndo()
    {
        barUndo.IsVisible = !_rawMode && Draft.Undo.Count > 0;
        txtUndoMessage.Text = Draft.Undo.TryPeek(out var entry) ? entry.Message : string.Empty;
    }

    private void RunUndo()
    {
        if (Draft.Undo.TryPop(out var entry)) entry.Action();
        RefreshUndo();
    }

    private void ClearUndo()
    {
        Draft.Undo.Clear();
        RefreshUndo();
    }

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
        var placementLabel = row.Placement == UserRulePlacement.Bottom
            ? Loc.Get("V2F_PlacementBottom")
            : Loc.Get("V2F_PlacementTop");
        return row.Type.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Value.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Policy.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Flags.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || row.Error.Contains(_search, StringComparison.OrdinalIgnoreCase)
            || placementLabel.Contains(_search, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateStatus()
    {
        var rules = _entries.Where(x => x.Kind is UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule).ToList();
        var errors = rules.Count(x => x.Kind == UserRuleEntryKind.Rule && x.Error is not null)
            + _entries.Count(x => x.Kind == UserRuleEntryKind.Invalid);
        txtCount.Text = Loc.Format("V2F_RuleCount", rules.Count(x => x.Enabled), rules.Count);
        txtErrors.Text = errors == 0 ? Loc.Get("V2F_NoErrors") : Loc.Format("V2F_Errors", errors);
        txtErrors.Foreground = errors == 0 ? ThemeBrush("V2FluxMutedBrush") : ThemeBrush("V2FluxDangerBrush");
        if (errors == 0)
        {
            txtError.Text = string.Empty;
        }
        UpdateDuplicateButton();
    }

    private void UpdateDuplicateButton()
    {
        if (btnDuplicate is not null && gridRules is not null)
        {
            btnDuplicate.IsEnabled = gridRules.SelectedItem is RuleRow;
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

}
