using System.Diagnostics;
using Avalonia.Media.Imaging;
using ServiceLib.Handler.Data;
using ServiceLib.V2Flux;
using ServiceLib.ViewModels;
using V2Flux.Core;
using V2Flux.Integration;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Common;

public sealed record RunningProcessEntry(
    string Name,
    string? ExecutablePath,
    string? FolderPath,
    int InstanceCount,
    Bitmap? Icon = null)
{
    public string DisplayTitle => InstanceCount > 1 ? $"{Name} ({InstanceCount})" : Name;
    public string DisplayPath => string.IsNullOrWhiteSpace(ExecutablePath) ? Name : ExecutablePath;
    public bool CanAddFolder => !string.IsNullOrWhiteSpace(FolderPath);
    public bool HasIcon => Icon is not null;
}

/// <summary>
/// Shared helper for enumerating running processes and creating/saving exact exe
/// or folder routing rules from both the Rules Editor and Connections Monitor.
/// </summary>
public static class V2FluxProcessRuleActions
{
    public static IReadOnlyList<RunningProcessEntry> EnumerateRunningProcesses()
    {
        var grouped = new Dictionary<string, (string Name, string? Exe, string? Folder, int Count)>(StringComparer.OrdinalIgnoreCase);
        var processes = Process.GetProcesses();
        foreach (var proc in processes)
        {
            try
            {
                var rawName = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }
                string? exePath = null;
                try
                {
                    exePath = proc.MainModule?.FileName;
                }
                catch
                {
                    exePath = null;
                }

                string? folder = null;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    try
                    {
                        folder = Path.GetDirectoryName(exePath);
                    }
                    catch
                    {
                        folder = null;
                    }
                }

                var key = !string.IsNullOrWhiteSpace(exePath) ? exePath : rawName;
                if (grouped.TryGetValue(key, out var existing))
                {
                    grouped[key] = (existing.Name, existing.Exe, existing.Folder, existing.Count + 1);
                }
                else
                {
                    var displayName = !string.IsNullOrWhiteSpace(exePath)
                        ? Path.GetFileName(exePath)
                        : rawName;
                    grouped[key] = (displayName, exePath, folder, 1);
                }
            }
            catch
            {
                // Ignore inaccessible/exited processes.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return grouped.Values
            .Select(x => new RunningProcessEntry(
                x.Name,
                x.Exe,
                x.Folder,
                x.Count,
                V2FluxProcessIconProvider.TryGetIcon(x.Exe)))
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ExecutablePath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool IsSystemProcessPath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return false;
        }

        var normalizedPosix = exePath.Replace('\\', '/');
        if (normalizedPosix.StartsWith("/System/", StringComparison.OrdinalIgnoreCase)
            || normalizedPosix.StartsWith("/usr/libexec/", StringComparison.OrdinalIgnoreCase)
            || normalizedPosix.StartsWith("/usr/sbin/", StringComparison.OrdinalIgnoreCase)
            || normalizedPosix.StartsWith("/sbin/", StringComparison.OrdinalIgnoreCase)
            || normalizedPosix.StartsWith("/Library/Apple/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = exePath.Replace('/', '\\');
        if (StartsWithDirectory(normalized, @"C:\Windows"))
        {
            return true;
        }

        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir))
        {
            return StartsWithDirectory(normalized, winDir.Replace('/', '\\').TrimEnd('\\'));
        }

        return false;
    }

    private static bool StartsWithDirectory(string path, string dir)
    {
        if (!path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return path.Length == dir.Length || path[dir.Length] == '\\';
    }

    public static UserRule? BuildExactExeRule(
        string? exePath,
        string? processName,
        string policy,
        UserRulePlacement placement)
    {
        var path = exePath?.Trim();
        if (!string.IsNullOrWhiteSpace(path))
        {
            return PickedPathRuleBuilder.BuildAppRule(path, PickedPathRuleBuilder.MatchByPath, policy) with
            {
                Placement = placement
            };
        }

        var name = processName?.Trim();
        if (!string.IsNullOrWhiteSpace(name))
        {
            return PickedPathRuleBuilder.BuildAppRule(name, PickedPathRuleBuilder.MatchByName, policy) with
            {
                Placement = placement
            };
        }

        return null;
    }

    public static UserRule? BuildProcessFolderRule(
        string? exePath,
        string policy,
        UserRulePlacement placement)
    {
        var path = exePath?.Trim();
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        string? folder;
        var posixPath = path.Replace('\\', '/');
        var appContentsIdx = posixPath.IndexOf(".app/Contents/", StringComparison.OrdinalIgnoreCase);
        if (appContentsIdx > 0)
        {
            // Cover the entire macOS .app bundle (Frameworks/, Helpers/, MacOS/).
            folder = path[..(appContentsIdx + 4)];
        }
        else
        {
            try
            {
                folder = Path.GetDirectoryName(path);
            }
            catch
            {
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        return PickedPathRuleBuilder.BuildFolderRule(folder, policy) with
        {
            Placement = placement
        };
    }

    public static bool TryInsertRule(
        List<UserRuleEntry> entries,
        UserRule rule,
        out string line,
        out string? duplicateMessage,
        out UserRuleEntry? insertedEntry)
    {
        line = PickedPathRuleBuilder.ToLine(rule);
        var duplicate = entries.Any(e =>
            e.Rule is { } existing
            && existing.Enabled
            && existing.Placement == rule.Placement
            && string.Equals(existing.Type, rule.Type, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Value, rule.Value, StringComparison.OrdinalIgnoreCase)
            && string.Equals(existing.Policy, rule.Policy, StringComparison.OrdinalIgnoreCase));
        if (duplicate)
        {
            duplicateMessage = Loc.Format("V2F_RuleDuplicateNotice", line);
            insertedEntry = null;
            return false;
        }

        var entry = new UserRuleEntry
        {
            Kind = rule.Enabled ? UserRuleEntryKind.Rule : UserRuleEntryKind.DisabledRule,
            Rule = rule,
            Error = UserRulesDocument.Validate(rule)
        };
        if (rule.Placement == UserRulePlacement.Top)
        {
            var lastTopIndex = entries.FindLastIndex(e => e.Rule is not null && e.Rule.Placement == UserRulePlacement.Top);
            entries.Insert(lastTopIndex >= 0 ? lastTopIndex + 1 : 0, entry);
        }
        else
        {
            entries.Add(entry);
        }

        duplicateMessage = null;
        insertedEntry = entry;
        return true;
    }

    public static (bool Added, string Message) FormatSaveOutcome(RuleSaveResult result, string line, bool globalRules)
    {
        switch (result.Outcome)
        {
            case RuleSaveOutcome.Invalid:
                return (false, Loc.Format("V2F_RuleInvalid", result.Count, result.Error));
            case RuleSaveOutcome.WriteFailed:
                return (false, Loc.Get("V2F_RuleWriteFailed"));
            case RuleSaveOutcome.ApplyFailed:
                return (true, Loc.Format("V2F_RuleApplyFailed", result.Count, result.Error));
            case RuleSaveOutcome.Unconfirmed:
                return (true, Loc.Format("V2F_RuleUnconfirmed", result.Count));
            case RuleSaveOutcome.RestartRequired:
                StatusBarViewModel.Instance.ReloadRequested.Publish();
                return (true, Loc.Format("V2F_RuleAddedRestartNotice", line));
            case RuleSaveOutcome.Inactive:
                return (true, Loc.Format("V2F_RuleAddedNotice", line));
            case RuleSaveOutcome.Applied:
                return (true, Loc.Format("V2F_RuleAddedAppliedNotice", line));
            default:
                return (true, Loc.Format("V2F_RuleAddedNotice", line));
        }
    }

    public static async Task<(bool Added, string Message)> SaveAndApplyRuleAsync(UserRule rule, bool? globalRulesOverride = null)
    {
        var config = ConfigTextHandler.Config;
        config.V2FluxItem ??= new();

        var globalRules = globalRulesOverride
            ?? string.Equals(config.V2FluxItem.RoutingMode, "global", StringComparison.OrdinalIgnoreCase);
        var currentText = globalRules ? config.V2FluxItem.GlobalRulesText : config.V2FluxItem.UserRulesText;
        var entries = UserRulesDocument.Parse(currentText ?? string.Empty, MihomoConfigGenerator.ProxyName).ToList();

        if (!TryInsertRule(entries, rule, out var line, out var duplicateMessage, out _))
        {
            return (false, duplicateMessage!);
        }

        var serialized = UserRulesDocument.Serialize(entries);
        var result = await RuleSaveService.Instance.SaveAsync(serialized, globalRules);
        return FormatSaveOutcome(result, line, globalRules);
    }
}
