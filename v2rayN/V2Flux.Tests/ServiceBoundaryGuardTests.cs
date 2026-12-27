using System.Text.RegularExpressions;

namespace V2Flux.Tests;

/// <summary>
/// Architectural guardrails ensuring new features route state mutations, reloads,
/// config generation, and process termination through existing specialized services
/// instead of bypassing them.
/// </summary>
public class ServiceBoundaryGuardTests
{
    private static readonly Regex CommentStripper = new(
        @"@""(?:""""|[^""])*""|""(?:\\.|[^""\\])*""|//[^\r\n]*|/\*[\s\S]*?\*/",
        RegexOptions.Compiled);

    private static string SolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "v2Flux.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate v2Flux.slnx from " + AppContext.BaseDirectory);
    }

    private static IEnumerable<string> EnumerateProjectCsFiles(string root, params string[] projectFolders)
    {
        foreach (var folder in projectFolders)
        {
            var projectPath = Path.Combine(root, folder);
            if (!Directory.Exists(projectPath))
            {
                continue;
            }
            foreach (var file in Directory.EnumerateFiles(projectPath, "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
                    || rel.Contains("/obj/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                yield return file;
            }
        }
    }

    private static string RelativePath(string root, string fullPath)
        => Path.GetRelativePath(root, fullPath).Replace('\\', '/');

    private static string StripComments(string source)
        => CommentStripper.Replace(source, match =>
        {
            var value = match.Value;
            if (value.StartsWith("//", StringComparison.Ordinal) || value.StartsWith("/*", StringComparison.Ordinal))
            {
                return new string(value.Where(c => c == '\n').ToArray());
            }
            return value;
        });

    private static List<string> FindViolations(
        string root,
        string[] projects,
        Regex pattern,
        HashSet<string> allowedFiles,
        string guidance)
    {
        var violations = new List<string>();
        foreach (var file in EnumerateProjectCsFiles(root, projects))
        {
            var rel = RelativePath(root, file);
            if (allowedFiles.Contains(rel))
            {
                continue;
            }
            var code = StripComments(File.ReadAllText(file));
            var matches = pattern.Matches(code);
            if (matches.Count > 0)
            {
                violations.Add($"{rel} ({matches.Count} hit(s)): {guidance}");
            }
        }
        return violations;
    }

    [Test]
    public async Task UserAndGlobalRulesAreOnlyWrittenThroughRuleSaveService()
    {
        var root = SolutionRoot();
        var violations = new List<string>();

        violations.AddRange(FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"\b(?:UserRulesText|GlobalRulesText)\s*=(?!=)"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ServiceLib/V2Flux/Application/ConfigTextHandler.Rules.cs",
                "ServiceLib/Handler/Data/ConfigTextHandler.cs",
                "ServiceLib/Models/Configs/ConfigItems.cs",
            },
            "Do not assign UserRulesText/GlobalRulesText directly; save via RuleSaveService.Instance.SaveAsync."));

        violations.AddRange(FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"ConfigTextHandler\.SaveRulesAsync\b"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "V2Flux/Integration/RuleSaveService.cs",
                "ServiceLib/V2Flux/Application/ConfigTextHandler.Rules.cs",
            },
            "Do not call ConfigTextHandler.SaveRulesAsync directly; use RuleSaveService.Instance.SaveAsync."));

        var rulesViewGroup = EnumerateProjectCsFiles(root, "v2rayN.Desktop")
            .Where(f => Path.GetFileName(f).StartsWith("V2FluxRulesView", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var rulesViewUsesService = rulesViewGroup.Any(f =>
            StripComments(File.ReadAllText(f)).Contains("RuleSaveService", StringComparison.Ordinal));

        var serializeRegex = new Regex(@"UserRulesDocument\.Serialize\s*\(");
        foreach (var file in EnumerateProjectCsFiles(root, "v2rayN.Desktop"))
        {
            var rel = RelativePath(root, file);
            var code = StripComments(File.ReadAllText(file));
            if (!serializeRegex.IsMatch(code))
            {
                continue;
            }
            var fileName = Path.GetFileName(file);
            if (fileName.StartsWith("V2FluxRulesView", StringComparison.OrdinalIgnoreCase))
            {
                if (!rulesViewUsesService)
                {
                    violations.Add($"{rel}: V2FluxRulesView serializes rules without delegating persistence to RuleSaveService.");
                }
            }
            else if (fileName is "V2FluxProcessRuleActions.cs" or "V2FluxUserRulesWindow.axaml.cs")
            {
                if (!code.Contains("RuleSaveService", StringComparison.Ordinal))
                {
                    violations.Add($"{rel}: serializes rules without delegating persistence to RuleSaveService.");
                }
            }
            else
            {
                violations.Add($"{rel}: calls UserRulesDocument.Serialize outside approved rule-saving components.");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task HotReloadIsOnlyTriggeredBySpecializedServices()
    {
        var root = SolutionRoot();
        var violations = new List<string>();

        violations.AddRange(FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"\bTryHotReloadConfigAsync\b"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "V2Flux/Integration/RuleSaveService.cs",
                "V2Flux/Integration/ManagedControllerService.cs",
                "V2Flux/Integration/V2FluxHostImpl.cs",
                "ServiceLib/V2Flux/Application/ConnectionService.cs",
                "ServiceLib/V2Flux/V2FluxHost.cs",
                "ServiceLib/V2Flux/V2FluxHostContracts.cs",
            },
            "Do not call TryHotReloadConfigAsync directly; go through RuleSaveService or ConnectionService."));

        violations.AddRange(FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"ClashApiManager\.ReloadConfig(?:AtAsync)?\s*\("),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "V2Flux/Integration/ManagedControllerService.cs",
                "ServiceLib/V2Flux/Runtime/CoreManager.HotSwitch.cs",
                "ServiceLib/Manager/ClashApiManager.cs",
            },
            "Do not call ClashApiManager.ReloadConfig directly; use ManagedControllerService/RuleSaveService/CoreManager.HotSwitch."));

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task DesktopLayerNeverAccessesLowLevelCoreOrPlanInternalsDirectly()
    {
        var root = SolutionRoot();
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop"],
            new Regex(@"V2FluxHost\.Plan\.|CoreManager\.Instance\.(?:LoadCore|CoreStop)\b|ClashApiManager\.|MihomoConfigGenerator\.Generate\b"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            "Desktop UI must use high-level services (RuleSaveService, ConnectionService, StatusBarViewModel) instead of low-level core/plan APIs.");

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task RoutingModeIsOnlyMutatedByConnectionService()
    {
        var root = SolutionRoot();
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"\.RoutingMode\s*=(?!=)"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ServiceLib/V2Flux/Application/ConnectionService.cs",
                "ServiceLib/Models/Configs/ConfigItems.cs",
                "ServiceLib/Handler/Data/ConfigTextHandler.cs",
            },
            "Do not mutate RoutingMode directly; use ConnectionService.");

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task TunConfigFlagIsOnlyMutatedByTunCoordinators()
    {
        var root = SolutionRoot();
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"TunModeItem\.EnableTun\s*=(?!=)"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ServiceLib/V2Flux/Application/ConnectionService.cs",
                "ServiceLib/V2Flux/Application/TunActivation.cs",
                "ServiceLib/Handler/Data/ConfigTextHandler.cs",
            },
            "Do not mutate TunModeItem.EnableTun directly; use ConnectionService or TunActivation.");

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task MihomoConfigGenerationIsRestrictedToV2FluxIntegration()
    {
        var root = SolutionRoot();
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"MihomoConfigGenerator\.Generate\b"),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "V2Flux/Core/MihomoConfigGenerator.cs",
                "V2Flux/Integration/ManagedPlanService.cs",
                "V2Flux/Integration/ManagedControllerService.cs",
                "V2Flux/Integration/ConfigViewService.cs",
            },
            "Do not call MihomoConfigGenerator.Generate directly outside V2Flux/Integration.");

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task DesktopProcessTerminationUsesV2FluxProcessKiller()
    {
        var root = SolutionRoot();
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop"],
            new Regex(@"\.Kill\s*\("),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            "Do not call Process.Kill directly from Desktop; use ServiceLib.V2Flux.V2FluxProcessKiller.");

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task TrayPopupOwnershipAndRightClickInterceptStayCentralized()
    {
        var root = SolutionRoot();
        var builderRel = "v2rayN.Desktop/Views/V2Flux/V2FluxTrayMenuBuilder.cs";
        var violations = FindViolations(
            root,
            ["v2rayN.Desktop", "V2Flux", "ServiceLib"],
            new Regex(@"new\s+V2FluxTrayPopupWindow\s*\("),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { builderRel },
            "V2FluxTrayPopupWindow must only be created and managed by V2FluxTrayMenuBuilder.");

        var builderCode = StripComments(File.ReadAllText(Path.Combine(root, builderRel)));
        if (!builderCode.Contains("Window.WindowOpenedEvent", StringComparison.Ordinal)
            || !builderCode.Contains("AvaloniaTrayPopupRoot_", StringComparison.Ordinal))
        {
            violations.Add($"{builderRel}: must intercept AvaloniaTrayPopupRoot_ via Window.WindowOpenedEvent so Windows right-click opens V2FluxTrayPopupWindow.");
        }

        await Assert.That(violations).IsEmpty();
    }
}
