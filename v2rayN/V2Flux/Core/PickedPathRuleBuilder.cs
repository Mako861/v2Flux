namespace V2Flux.Core;

/// <summary>
/// Builds Mihomo user rules from a program file or a folder picked in the OS dialog.
/// Folder rules match every process started from that folder (and its subfolders),
/// mirroring the Xray "path/" sugar conversion (PROCESS-PATH-WILDCARD,&lt;folder&gt;*).
/// </summary>
public static class PickedPathRuleBuilder
{
    public const string MatchByName = "PROCESS-NAME";
    public const string MatchByPath = "PROCESS-PATH";
    public const string MatchFolder = "PROCESS-PATH-WILDCARD";

    public static UserRule BuildAppRule(string filePath, string matchType, string policy)
    {
        var path = (filePath ?? string.Empty).Trim();
        var value = string.Equals(matchType, MatchByPath, StringComparison.OrdinalIgnoreCase)
            ? RuleValueUtil.NormalizeProcessPath(path)
            : FileName(path);
        var type = string.Equals(matchType, MatchByPath, StringComparison.OrdinalIgnoreCase) ? MatchByPath : MatchByName;
        return new UserRule(type, value, NormalizePolicy(policy));
    }

    public static UserRule BuildFolderRule(string folderPath, string policy)
    {
        var folder = RuleValueUtil.NormalizeProcessPath((folderPath ?? string.Empty).Trim());
        if (folder.Length == 0)
        {
            return new UserRule(MatchFolder, string.Empty, NormalizePolicy(policy));
        }
        var separator = RuleValueUtil.IsWindowsDrivePath(folder) || folder.Contains('\\') ? '\\' : '/';
        // "C:\Games\" -> "C:\Games\*", "C:\" -> "C:\*", "/opt/app/" -> "/opt/app/*".
        var trimmed = folder.TrimEnd('\\', '/');
        return new UserRule(MatchFolder, $"{trimmed}{separator}*", NormalizePolicy(policy));
    }

    public static string ToLine(UserRule rule) => $"{rule.Type},{rule.Value},{rule.Policy}";

    private static string FileName(string path)
    {
        var index = path.LastIndexOfAny(['\\', '/']);
        return index >= 0 ? path[(index + 1)..] : path;
    }

    private static string NormalizePolicy(string? policy)
        => UserRulesDocument.TryNormalizePolicy(policy ?? "DIRECT", out var normalized) ? normalized : "DIRECT";
}
