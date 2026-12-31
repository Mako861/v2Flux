#nullable enable
using System.ComponentModel;
using System.Runtime.CompilerServices;
using V2Flux.Core;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views;

/// <summary>Editable view of a single rules-document entry.</summary>
public sealed class RuleRow : INotifyPropertyChanged
{
    public UserRuleEntry Entry { get; }

    public RuleRow(UserRuleEntry entry)
    {
        Entry = entry;
    }

    public bool Enabled
    {
        get => Entry.Kind == UserRuleEntryKind.Rule;
        set
        {
            if (value == Enabled)
            {
                return;
            }
            Entry.Kind = value ? UserRuleEntryKind.Rule : UserRuleEntryKind.DisabledRule;
            Revalidate();
            OnPropertyChanged();
        }
    }

    public string Type
    {
        get => Entry.Rule?.Type ?? string.Empty;
        set
        {
            if (Entry.Rule is null || Entry.Rule.Type == value)
            {
                return;
            }
            Entry.Rule = Entry.Rule with { Type = value };
            Revalidate();
            OnPropertyChanged();
        }
    }

    public string Value
    {
        get => Entry.Rule?.Value ?? string.Empty;
        set
        {
            if (Entry.Rule is null || Entry.Rule.Value == value)
            {
                return;
            }
            Entry.Rule = Entry.Rule with { Value = value };
            Revalidate();
            OnPropertyChanged();
        }
    }

    public string Policy
    {
        get
        {
            if (Entry.Rule is null)
            {
                return "DIRECT";
            }
            return UserRulesDocument.TryNormalizePolicy(Entry.Rule.Policy, out var normalized) ? normalized : Entry.Rule.Policy;
        }
        set
        {
            if (Entry.Rule is null || Entry.Rule.Policy == value)
            {
                return;
            }
            Entry.Rule = Entry.Rule with { Policy = value };
            Revalidate();
            OnPropertyChanged();
        }
    }

    public string Flags
    {
        get => Entry.Rule?.Flags is { Count: > 0 } flags ? string.Join(',', flags) : string.Empty;
        set
        {
            if (Entry.Rule is null)
            {
                return;
            }
            // Preserve unknown flags so Revalidate reports them instead of
            // silently dropping part of the rule.
            var flags = value
                .Split([','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            Entry.Rule = Entry.Rule with { Flags = flags };
            Revalidate();
            OnPropertyChanged();
        }
    }

    public string Error => Entry.Error ?? string.Empty;

    public UserRulePlacement Placement
    {
        get => Entry.Rule?.Placement ?? UserRulePlacement.Top;
        set
        {
            if (Entry.Rule is null || Entry.Rule.Placement == value)
            {
                return;
            }
            Entry.Rule = Entry.Rule with { Placement = value };
            OnPropertyChanged();
            OnPropertyChanged(nameof(PlacementIndex));
        }
    }

    public int PlacementIndex
    {
        get => Placement == UserRulePlacement.Bottom ? 1 : 0;
        set
        {
            if (value < 0)
            {
                return;
            }
            Placement = value == 1 ? UserRulePlacement.Bottom : UserRulePlacement.Top;
        }
    }

    public void Revalidate()
    {
        Entry.Error = Entry.Rule is null ? Loc.Get("V2F_MissingRule") : UserRulesDocument.Validate(Entry.Rule);
        OnPropertyChanged(nameof(Error));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
