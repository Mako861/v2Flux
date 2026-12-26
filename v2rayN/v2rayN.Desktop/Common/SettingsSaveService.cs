namespace v2rayN.Desktop.Common;

internal sealed class SettingsSaveService(Func<Action<Config>, Task<int>> save, Action requestReload)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Action<Config>> _draft = [];

    public bool HasChanges => _draft.Count != 0;

    public void Stage<T>(string key, T value, Action<Config, T> assign)
    {
        _draft[key] = config => assign(config, value);
    }

    public void StageCoreType(EConfigType type, ECoreType core)
    {
        _draft[$"CoreType.{type}"] = config =>
        {
            config.CoreTypeItem ??= [];
            var entry = config.CoreTypeItem.FirstOrDefault(x => x.ConfigType == type);
            if (entry is null)
            {
                config.CoreTypeItem.Add(new CoreTypeItem { ConfigType = type, CoreType = core });
            }
            else
            {
                entry.CoreType = core;
            }
        };
    }

    public void Discard()
    {
        _draft.Clear();
    }

    public async Task<bool> SaveImmediateAsync(Action<Config> edit, Func<Task>? afterSave)
    {
        await _gate.WaitAsync();
        try
        {
            if (await save(edit) != 0)
            {
                return false;
            }
            if (afterSave is not null)
            {
                await afterSave();
            }
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> SaveCoreAsync()
    {
        var batch = _draft.ToArray();
        if (batch.Length == 0)
        {
            return true;
        }

        await _gate.WaitAsync();
        try
        {
            var result = await save(config =>
            {
                foreach (var edit in batch)
                {
                    edit.Value(config);
                }
            });
            if (result != 0)
            {
                return false;
            }

            // A user may edit the same field again during the write.
            foreach (var edit in batch)
            {
                if (_draft.TryGetValue(edit.Key, out var current) && ReferenceEquals(current, edit.Value))
                {
                    _draft.Remove(edit.Key);
                }
            }
            requestReload();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }
}
