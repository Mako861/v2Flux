#nullable enable
using AvaloniaEdit.Document;
using V2Flux.Core;

namespace v2rayN.Desktop.Views.V2Flux;

// Each tab owns its editor document and native undo stack.
internal sealed class RuleDraft
{
    internal TextDocument Document { get; } = new();
    internal List<UserRuleEntry> Entries { get; } = [];
    internal Stack<(string Message, Action Action)> Undo { get; } = new();
    internal bool Raw { get; set; }
    internal string? Baseline { get; set; }
    internal string CleanText { get; set; } = string.Empty;

    internal bool IsDirty => Baseline is not null &&
        (Raw ? Document.Text : UserRulesDocument.Serialize(Entries)) != CleanText;

    internal bool ShouldReload(string persisted)
        => Baseline is null || (Baseline != persisted && !IsDirty);

    internal void Reset(string persisted)
    {
        Baseline = persisted;
        Entries.Clear();
        Entries.AddRange(UserRulesDocument.Parse(persisted, MihomoConfigGenerator.ProxyName));
        CleanText = UserRulesDocument.Serialize(Entries);
        Document.Text = CleanText;
        Document.UndoStack.ClearAll();
        Undo.Clear();
    }
}
