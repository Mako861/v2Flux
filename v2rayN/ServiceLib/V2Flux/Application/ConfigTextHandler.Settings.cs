#nullable enable
namespace ServiceLib.Handler.Data;

public static partial class ConfigTextHandler
{
    /// <summary>
    /// Apply captured values to a snapshot, then to the live configuration only
    /// after a successful write. The edit must contain only field assignments.
    /// </summary>
    public static Task<int> SaveSettingsAsync(Action<Config> edit)
    {
        return SaveConfigAsync(live => SaveSettingsAsync(live, edit, WriteConfigAsync));
    }

    internal static async Task<int> SaveSettingsAsync(Config live, Action<Config> edit,
        Func<Config, Task<int>> write)
    {
        // Preserve explicit nulls, including fields with non-null initializers.
        var snapshot = JsonUtils.Deserialize<Config>(JsonUtils.Serialize(live, false, true));
        if (snapshot is null)
        {
            return -1;
        }

        edit(snapshot);
        if (await write(snapshot) != 0)
        {
            return -1;
        }

        edit(live);
        return 0;
    }
}
