using ServiceLib.Handler.Data;
using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Integration;

public enum RuleSaveOutcome
{
    Invalid,
    WriteFailed,
    Conflict,
    Inactive,
    Applied,
    Unconfirmed,
    RestartRequired,
    ApplyFailed
}

public sealed record RuleSaveResult(RuleSaveOutcome Outcome, int Count = 0, string? Error = null);

public sealed class RuleSaveService
{
    public static RuleSaveService Instance { get; } = new(
        ConfigTextHandler.SaveRulesAsync,
        () => ConfigTextHandler.Config.V2FluxItem?.RoutingMode,
        () => V2FluxHost.Plan.TryHotReloadConfigAsync());

    private readonly Func<string, bool, Task<int>> _save;
    private readonly Func<string?> _routingMode;
    private readonly Func<Task<RetResult>> _apply;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public event Action<bool>? RulesSaved;

    internal RuleSaveService(Func<string, bool, Task<int>> save, Func<string?> routingMode, Func<Task<bool>> apply)
        : this(save, routingMode, async () => new RetResult(await apply(), null, null))
    {
    }

    internal RuleSaveService(Func<string, bool, Task<int>> save, Func<string?> routingMode, Func<Task<RetResult>> apply)
    {
        _save = save;
        _routingMode = routingMode;
        _apply = apply;
    }

    public async Task<RuleSaveResult> SaveAsync(string text, bool globalRules, Func<bool>? stillCurrent = null)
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
        var saved = false;
        RuleSaveResult result;
        await _gate.WaitAsync();
        try
        {
            // Check after taking the shared editor gate, including queued saves.
            if (stillCurrent is not null && !stillCurrent())
            {
                return new(RuleSaveOutcome.Conflict);
            }
            if (await _save(text, globalRules) != 0)
            {
                return new(RuleSaveOutcome.WriteFailed);
            }
            saved = true;

            var count = entries.Count(x => x.Kind == UserRuleEntryKind.Rule);
            if (string.Equals(_routingMode(), "global", StringComparison.OrdinalIgnoreCase) != globalRules)
            {
                result = new(RuleSaveOutcome.Inactive, count);
            }
            else
            {
                try
                {
                    var applyResult = await _apply();
                    if (applyResult.Success)
                    {
                        result = new(RuleSaveOutcome.Applied, count);
                    }
                    else if (applyResult.Data is ManagedControllerService.ReloadVerifyStatus.Unconfirmed
                        || string.Equals(applyResult.Msg, V2FluxText.HotReloadRulesNotConfirmed, StringComparison.Ordinal))
                    {
                        result = new(RuleSaveOutcome.Unconfirmed, count, applyResult.Msg);
                    }
                    else
                    {
                        result = new(RuleSaveOutcome.RestartRequired, count);
                    }
                }
                catch (Exception ex)
                {
                    result = new(RuleSaveOutcome.ApplyFailed, count, ex.GetType().Name);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        if (saved)
        {
            InvokeRulesSaved(globalRules);
        }
        return result;
    }

    private void InvokeRulesSaved(bool globalRules)
    {
        var handlers = RulesSaved;
        if (handlers is null)
        {
            return;
        }
        foreach (Action<bool> handler in handlers.GetInvocationList())
        {
            try
            {
                handler(globalRules);
            }
            catch (Exception ex)
            {
                ServiceLib.Common.Logging.SaveLog($"RuleSaveService.RulesSaved subscriber failed: {ex.GetType().Name}");
            }
        }
    }
}
