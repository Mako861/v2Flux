using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using V2Flux.Integration;

namespace v2rayN.Desktop.Common;

internal static class RuleSaveFeedback
{
    public static string? Show(RuleSaveResult result, bool globalRules)
    {
        var count = result.Count;
        switch (result.Outcome)
        {
            case RuleSaveOutcome.Invalid:
                return Loc.Format("V2F_RuleInvalid", count, result.Error);
            case RuleSaveOutcome.WriteFailed:
                return Loc.Get("V2F_RuleWriteFailed");
            case RuleSaveOutcome.ApplyFailed:
                return Loc.Format("V2F_RuleApplyFailed", count, result.Error);
            case RuleSaveOutcome.Inactive:
                var target = Loc.Get(globalRules ? "V2F_ModeGlobal" : "V2F_ModeRules");
                NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_RuleInactive", count, target));
                break;
            case RuleSaveOutcome.Applied:
                NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_RuleApplied", count));
                break;
            case RuleSaveOutcome.Unconfirmed:
                NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_RuleUnconfirmed", count));
                break;
            case RuleSaveOutcome.RestartRequired:
                NoticeManager.Instance.SendMessageAndEnqueue(Loc.Format("V2F_RuleRestart", count));
                StatusBarViewModel.Instance.ReloadRequested.Publish();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(result));
        }
        return null;
    }
}
