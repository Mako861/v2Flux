#nullable enable
namespace ServiceLib.Handler.Data;

public static partial class ConfigTextHandler
{
    public static Task<int> SaveRulesAsync(string text, bool globalRules)
    {
        return SaveConfigAsync(live => SaveRulesAsync(live, text, globalRules, WriteConfigAsync));
    }

    internal static Task<int> SaveRulesAsync(Config live, string text, bool globalRules,
        Func<Config, Task<int>> write)
    {
        return SaveSettingsAsync(live, SetRules, write);

        void SetRules(Config config)
        {
            config.V2FluxItem ??= new();
            if (globalRules)
            {
                config.V2FluxItem.GlobalRulesText = text;
            }
            else
            {
                config.V2FluxItem.UserRulesText = text;
            }
        }
    }
}
