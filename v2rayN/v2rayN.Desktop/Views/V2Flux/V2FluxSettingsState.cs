#nullable enable
using ReactiveUI;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

internal sealed class V2FluxSettingsState(SettingsSaveService settings) : ReactiveObject
{
    private readonly Dictionary<object, Action<Config>> _pending = [];
    private bool _sawBusy;
    private int _generation;
    private bool _waiting;

    internal bool Waiting
    {
        get => _waiting;
        private set => this.RaiseAndSetIfChanged(ref _waiting, value);
    }
    internal bool HasChanges => settings.HasChanges;
    internal bool IsPending(object source) => _pending.ContainsKey(source);

    internal void Discard() => settings.Discard();
    internal void Stage<T>(string name, T value, Action<Config, T> set) => settings.Stage(name, value, set);
    internal void StageCoreType(EConfigType type, ECoreType core) => settings.StageCoreType(type, core);
    internal Task<bool> SaveCoreAsync() => settings.SaveCoreAsync();

    // A superseded operation must not revert a newer control value.
    internal async Task<bool?> SaveImmediateAsync(object source, Action<Config> edit, Func<Task>? afterSave)
    {
        _pending[source] = edit;
        try
        {
            var saved = await settings.SaveImmediateAsync(edit, afterSave);
            return ReferenceEquals(_pending.GetValueOrDefault(source), edit) ? saved : null;
        }
        finally
        {
            if (ReferenceEquals(_pending.GetValueOrDefault(source), edit)) _pending.Remove(source);
        }
    }

    internal int BeginReload(bool busy)
    {
        Waiting = true;
        _sawBusy = busy;
        return ++_generation;
    }

    internal void EndReload() => Waiting = false;
    internal bool CanComplete(int generation) => Waiting && _generation == generation;
    internal bool ObserveBusy(bool busy)
    {
        if (!Waiting) return false;
        _sawBusy |= busy;
        return _sawBusy && !busy;
    }
}
