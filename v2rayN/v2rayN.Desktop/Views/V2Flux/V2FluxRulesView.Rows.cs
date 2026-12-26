using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using ServiceLib.V2Flux;
using V2Flux.Core;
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
        ShowUndo(Loc.Format("V2F_Added", PickedPathRuleBuilder.ToLine(rule)), () =>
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
        txtCount.Text = Loc.Format("V2F_RuleCount", rules.Count(x => x.Enabled), rules.Count);
        txtErrors.Text = errors == 0 ? Loc.Get("V2F_NoErrors") : Loc.Format("V2F_Errors", errors);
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

}
