using ServiceLib.Handler.Data;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

public enum RuleSaveOutcome
{
    Invalid,
    WriteFailed,
    Inactive,
    Applied,
    RestartRequired,
    ApplyFailed
}

public sealed record RuleSaveResult(RuleSaveOutcome Outcome, int Count = 0, string? Error = null);

public sealed class RuleSaveService
{
    public static RuleSaveService Instance { get; } = new(
        ConfigTextHandler.SaveRulesAsync,
        () => ConfigTextHandler.Config.V2FluxItem.RoutingMode,
        async () => (await V2FluxHost.Plan.TryHotReloadConfigAsync()).Success);

    private readonly Func<string, bool, Task<int>> _save;
    private readonly Func<string?> _routingMode;
    private readonly Func<Task<bool>> _apply;
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal RuleSaveService(Func<string, bool, Task<int>> save, Func<string?> routingMode, Func<Task<bool>> apply)
    {
        _save = save;
        _routingMode = routingMode;
        _apply = apply;
    }

    public async Task<RuleSaveResult> SaveAsync(string text, bool globalRules)
    {
        var entries = UserRulesDocument.Parse(text, MihomoConfigGenerator.ProxyName);
        var errors = entries.Where(x => x.Kind == UserRuleEntryKind.Rule && x.Error is not null).ToList();
        var invalid = entries.Where(x => x.Kind == UserRuleEntryKind.Invalid).ToList();
        if (errors.Count + invalid.Count > 0)
        {
            return new(RuleSaveOutcome.Invalid, errors.Count + invalid.Count,
                errors.FirstOrDefault()?.Error ?? invalid.FirstOrDefault()?.Error);
        }

        // Both editors share this gate. A second save must not replace the first
        // document while its hot reload is still reading the active configuration.
        await _gate.WaitAsync();
        try
        {
            if (await _save(text, globalRules) != 0)
            {
                return new(RuleSaveOutcome.WriteFailed);
            }

            var count = entries.Count(x => x.Kind == UserRuleEntryKind.Rule);
            if (string.Equals(_routingMode(), "global", StringComparison.OrdinalIgnoreCase) != globalRules)
            {
                return new(RuleSaveOutcome.Inactive, count);
            }

            try
            {
                return new(await _apply() ? RuleSaveOutcome.Applied : RuleSaveOutcome.RestartRequired, count);
            }
            catch (Exception ex)
            {
                return new(RuleSaveOutcome.ApplyFailed, count, ex.GetType().Name);
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
