#nullable enable
using System.Collections.ObjectModel;
using ReactiveUI;
using V2Flux.Core;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

internal sealed class V2FluxRulesState : ReactiveObject
{
    private readonly RuleDraft[] _drafts = [new(), new()];
    private bool _global;
    private string _search = string.Empty;

    internal bool Global
    {
        get => _global;
        set
        {
            if (this.RaiseAndSetIfChanged(ref _global, value) == value)
            {
                this.RaisePropertyChanged(nameof(Draft));
            }
        }
    }

    internal RuleDraft Draft => _drafts[_global ? 1 : 0];
    internal bool HasUnsavedChanges => _drafts.Any(d => d.IsDirty);
    internal ObservableCollection<RuleRow> Rows { get; } = [];

    internal string Search
    {
        get => _search;
        set => this.RaiseAndSetIfChanged(ref _search, value);
    }

    internal (int Enabled, int Total, int Errors) CountRules()
    {
        int enabled = 0, total = 0, errors = 0;
        foreach (var entry in Draft.Entries)
        {
            if (entry.Kind == UserRuleEntryKind.Invalid) errors++;
            if (entry.Kind is not (UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule)) continue;
            total++;
            if (entry.Enabled) enabled++;
            if (entry.Kind == UserRuleEntryKind.Rule && entry.Error is not null) errors++;
        }
        return (enabled, total, errors);
    }

    internal void RebuildRows()
    {
        Rows.Clear();
        foreach (var row in Draft.Entries
                     .Where(entry => entry.Kind is UserRuleEntryKind.Rule or UserRuleEntryKind.DisabledRule)
                     .Select(entry => new RuleRow(entry))
                     .Where(MatchesSearch))
        {
            Rows.Add(row);
        }
    }

    private bool MatchesSearch(RuleRow row)
    {
        if (Search.Length == 0)
        {
            return true;
        }
        var placementLabel = row.Placement == UserRulePlacement.Bottom
            ? Loc.Get("V2F_PlacementBottom")
            : Loc.Get("V2F_PlacementTop");
        return row.Type.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.Value.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.Policy.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.Flags.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || row.Error.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || placementLabel.Contains(Search, StringComparison.OrdinalIgnoreCase);
    }
}
