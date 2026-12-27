using System.Reflection;
using System.Text.RegularExpressions;
using ServiceLib.Models.Configs;

namespace V2Flux.Tests;

/// <summary>
/// Automated architecture guardrails preventing UI regressions across Views/V2Flux:
/// - dropped settings on config models
/// - hardcoded hex colors in XAML
/// - leaked += event subscriptions inside WhenActivated
/// - missing public parameterless constructors on Window classes (AVLN3001)
/// - missing base control styles in V2FluxStyles.axaml
/// </summary>
public class UiArchitectureGuardTests
{
    private static string DesktopRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "v2rayN.Desktop");
            if (File.Exists(Path.Combine(candidate, "v2rayN.Desktop.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate v2rayN.Desktop directory from " + AppContext.BaseDirectory);
    }

    [Test]
    public async Task SettingsCoverageMatchesConfigModels()
    {
        var root = DesktopRoot();
        var v2FluxDir = Path.Combine(root, "Views", "V2Flux");
        var combinedCode = string.Join('\n',
            Directory.GetFiles(v2FluxDir, "*.cs").Select(File.ReadAllText));

        // Explicitly documented non-V2FluxSettingsView properties.
        var allowlist = new HashSet<string>(StringComparer.Ordinal)
        {
            // V2FluxItem internal / migration / runtime state fields
            "V2FluxItem.KillSwitchEnabled", // Bound via StatusBarViewModel.KillSwitchOn / ToggleKillSwitchCmd
            "V2FluxItem.GlobalRulesDefaultSeeded",
            "V2FluxItem.DoubleClickDefaultApplied",
            "V2FluxItem.ThemeDefaultApplied",
            "V2FluxItem.TunMtuDefaultApplied",
            "V2FluxItem.TunOnly",
            "V2FluxItem.KillSwitchPausedUntil",
            "V2FluxItem.KillSwitchHard",
            "V2FluxItem.HardKillSwitchIntroShown",
            "V2FluxItem.OnboardingShown",
            "V2FluxItem.MinimalHomeMode",
            "V2FluxItem.ExpiryReminderShownBucket",

            // TunModeItem fields managed outside V2FluxSettingsView (Home/Tray/OptionSettingWindow)
            "TunModeItem.AutoSystemDnsToGateway",
            "TunModeItem.DnsMode",
            "TunModeItem.RouteExcludeAddress",

            // SpeedTestItem rare fields managed via OptionSettingWindow
            "SpeedTestItem.SpeedTestPageSize",
            "SpeedTestItem.SpeedTestDelayInterval",
        };

        var modelTypes = new[] { typeof(V2FluxItem), typeof(TunModeItem), typeof(SpeedTestItem) };
        var missing = new List<string>();
        foreach (var type in modelTypes)
        {
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var key = $"{type.Name}.{prop.Name}";
                if (allowlist.Contains(key))
                {
                    continue;
                }
                if (!combinedCode.Contains(prop.Name, StringComparison.Ordinal))
                {
                    missing.Add(key);
                }
            }
        }

        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task V2FluxXamlHasZeroHardcodedHexColors()
    {
        var root = DesktopRoot();
        var v2FluxDir = Path.Combine(root, "Views", "V2Flux");
        var hexRegex = new Regex(@"#[0-9A-Fa-f]{3,8}\b");
        var violations = new List<string>();

        foreach (var file in Directory.GetFiles(v2FluxDir, "*.axaml"))
        {
            var text = await File.ReadAllTextAsync(file);
            foreach (Match m in hexRegex.Matches(text))
            {
                violations.Add($"{Path.GetFileName(file)}: {m.Value}");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task WhenActivatedBlocksHaveNoLeakedEventSubscriptions()
    {
        var root = DesktopRoot();
        var v2FluxDir = Path.Combine(root, "Views", "V2Flux");
        var violations = new List<string>();

        foreach (var file in Directory.GetFiles(v2FluxDir, "*.axaml.cs"))
        {
            var text = await File.ReadAllTextAsync(file);
            foreach (Match m in Regex.Matches(text, @"WhenActivated\s*\(\s*\w+\s*=>\s*\{"))
            {
                var start = m.Index + m.Length;
                var depth = 1;
                var i = start;
                while (i < text.Length && depth > 0)
                {
                    if (text[i] == '{') depth++;
                    else if (text[i] == '}') depth--;
                    i++;
                }

                var block = text[start..Math.Max(start, i - 1)];
                var adds = Regex.Matches(block, @"[^\n;]*\+=\s*[^\n;]+")
                    .Select(x => x.Value.Trim())
                    // Locally created DispatcherTimer is stopped via disposables.
                    .Where(line => !line.Contains("_connTimer.Tick", StringComparison.Ordinal))
                    .ToList();
                var removes = Regex.Matches(block, @"[^\n;]*-=\s*[^\n;]+")
                    .Select(x => x.Value.Trim())
                    .ToList();

                if (adds.Count > removes.Count)
                {
                    violations.Add($"{Path.GetFileName(file)}: {adds.Count} '+=' vs {removes.Count} '-=' inside WhenActivated");
                }
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task V2FluxWindowsHavePublicParameterlessConstructors()
    {
        var root = DesktopRoot();
        var v2FluxDir = Path.Combine(root, "Views", "V2Flux");
        var violations = new List<string>();

        foreach (var file in Directory.GetFiles(v2FluxDir, "*Window.axaml.cs"))
        {
            var text = await File.ReadAllTextAsync(file);
            var cls = Regex.Match(text, @"public\s+partial\s+class\s+(\w+)");
            if (!cls.Success) continue;
            var name = cls.Groups[1].Value;
            if (!Regex.IsMatch(text, $@"public\s+{Regex.Escape(name)}\s*\(\s*\)"))
            {
                violations.Add($"{Path.GetFileName(file)} ({name})");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task V2FluxStylesCoversAllBaseControls()
    {
        var root = DesktopRoot();
        var stylesPath = Path.Combine(root, "Assets", "V2FluxStyles.axaml");
        var text = await File.ReadAllTextAsync(stylesPath);

        string[] requiredControls =
        [
            "TextBox",
            "ComboBox",
            "ComboBoxItem",
            "ToggleSwitch",
            "CheckBox",
            "FlyoutPresenter",
            "MenuFlyoutPresenter",
            "ContextMenu",
            "MenuItem",
            "NotificationCard"
        ];

        var missing = requiredControls
            .Where(ctrl => !Regex.IsMatch(text, $@"Selector=""{Regex.Escape(ctrl)}(?:[:\s/]|"")"))
            .ToList();

        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task V2FluxXamlHasZeroHardcodedCyrillicStrings()
    {
        var root = DesktopRoot();
        var targets = Directory.GetFiles(Path.Combine(root, "Views", "V2Flux"), "*.axaml")
            .Concat([
                Path.Combine(root, "Views", "MainWindow.axaml"),
                Path.Combine(root, "Views", "CheckUpdateView.axaml"),
            ]);

        var violations = new List<string>();
        var attrRegex = new Regex(@"[A-Za-z0-9_.]+=""([^""]*[А-Яа-яЁё][^""]*)""");
        var commentRegex = new Regex(@"<!--.*?-->", RegexOptions.Singleline);

        foreach (var file in targets)
        {
            var text = commentRegex.Replace(await File.ReadAllTextAsync(file), string.Empty);
            foreach (Match m in attrRegex.Matches(text))
            {
                violations.Add($"{Path.GetFileName(file)}: {m.Groups[1].Value}");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task LocalizationDictionariesHaveMatchingKeysAndCoverAllXamlReferences()
    {
        var root = DesktopRoot();
        var locDir = Path.Combine(root, "Assets", "Localization");
        var ruPath = Path.Combine(locDir, "Strings.ru.axaml");
        var enPath = Path.Combine(locDir, "Strings.en.axaml");

        var keyRegex = new Regex(@"x:Key=""(V2F_[A-Za-z0-9_]+)""");
        var ruKeys = keyRegex.Matches(await File.ReadAllTextAsync(ruPath))
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var enKeys = keyRegex.Matches(await File.ReadAllTextAsync(enPath))
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        await Assert.That(ruKeys.Count).IsGreaterThan(0);
        await Assert.That(ruKeys.SetEquals(enKeys)).IsTrue();

        var targets = Directory.GetFiles(Path.Combine(root, "Views", "V2Flux"), "*.axaml")
            .Concat([
                Path.Combine(root, "Views", "MainWindow.axaml"),
                Path.Combine(root, "Views", "CheckUpdateView.axaml"),
            ]);

        var refRegex = new Regex(@"\{DynamicResource\s+(V2F_[A-Za-z0-9_]+)\}");
        var missingRefs = new List<string>();
        foreach (var file in targets)
        {
            var text = await File.ReadAllTextAsync(file);
            foreach (Match m in refRegex.Matches(text))
            {
                var key = m.Groups[1].Value;
                if (!ruKeys.Contains(key) || !enKeys.Contains(key))
                {
                    missingRefs.Add($"{Path.GetFileName(file)}:{key}");
                }
            }
        }

        await Assert.That(missingRefs).IsEmpty();
    }
}
