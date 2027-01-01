using System.Reflection;
using System.Text.RegularExpressions;
using ServiceLib.Models.Configs;

namespace V2Flux.Tests;

/// <summary>
/// Automated architecture guardrails preventing UI regressions across Views/V2Flux:
/// - dropped settings on config models
/// - leaked += event subscriptions inside WhenActivated
/// - missing public parameterless constructors on Window classes (AVLN3001)
/// - missing base control styles in V2FluxStyles.axaml
/// </summary>
public class UiArchitectureGuardTests
{
    private static string DesktopRoot() => UiBindingAuditTests.DesktopRoot();

    internal static IEnumerable<string> CodeFiles(string root)
    {
        var views = Path.Combine(root, "Views");
        return Directory.EnumerateFiles(Path.Combine(views, "V2Flux"), "*.cs")
            .Concat(Directory.EnumerateFiles(views, "*.cs"))
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "Common"), "V2Flux*.cs"));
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
            "V2FluxItem.AntiBypassEnabled",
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
    public async Task WhenActivatedBlocksHaveNoLeakedEventSubscriptions()
    {
        var root = DesktopRoot();
        var v2FluxDir = Path.Combine(root, "Views", "V2Flux");
        var violations = new List<string>();

        foreach (var file in Directory.GetFiles(v2FluxDir, "*.cs"))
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
    public async Task AllV2FluxStyleClassesAreDefinedAndCentralized()
    {
        var root = DesktopRoot();
        var globalPath = Path.Combine(root, "Assets", "V2FluxStyles.axaml");
        var globalText = await File.ReadAllTextAsync(globalPath);
        var classDefRegex = new Regex(@"Selector=""[^""]*?\.(v2f-[a-zA-Z0-9_-]+)");
        var classUseRegex = new Regex(@"Classes=""([^""]+)""");

        static HashSet<string> Defs(Regex re, string text)
            => re.Matches(text).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        static HashSet<string> Uses(Regex re, string text)
            => re.Matches(text)
                .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Where(c => c.StartsWith("v2f-", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);

        var globalDefs = Defs(classDefRegex, globalText);
        var viewsRoot = Path.Combine(root, "Views");
        var localDefsByFile = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var usageFilesByClass = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var violations = new List<string>();

        foreach (var file in Directory.EnumerateFiles(viewsRoot, "*.axaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var text = await File.ReadAllTextAsync(file);
            var localDefs = Defs(classDefRegex, text);
            var uses = Uses(classUseRegex, text);
            localDefsByFile[rel] = localDefs;

            foreach (var cls in localDefs)
            {
                if (globalDefs.Contains(cls))
                {
                    violations.Add($"{rel}: redeclares global style class '{cls}' locally (keep only in V2FluxStyles.axaml).");
                }
            }

            foreach (var cls in uses)
            {
                if (!usageFilesByClass.TryGetValue(cls, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    usageFilesByClass[cls] = set;
                }
                set.Add(rel);

                if (!globalDefs.Contains(cls) && !localDefs.Contains(cls))
                {
                    violations.Add($"{rel}: uses undefined style class '{cls}' (missing from V2FluxStyles.axaml and local styles).");
                }
            }
        }

        foreach (var (cls, files) in usageFilesByClass)
        {
            if (!globalDefs.Contains(cls) && files.Count > 1)
            {
                violations.Add($"Style class '{cls}' is used in multiple views ({string.Join(", ", files)}) – promote it to V2FluxStyles.axaml.");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task XamlLocalAttributesDoNotShadowStyleSetters()
    {
        var root = DesktopRoot();
        var xns = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml");
        var globalPath = Path.Combine(root, "Assets", "V2FluxStyles.axaml");
        var globalDoc = System.Xml.Linq.XDocument.Load(globalPath);
        var viewsRoot = Path.Combine(root, "Views");
        var violations = new List<string>();

        static bool IsStateSelector(string selector)
            => selector.Contains(":pointerover", StringComparison.Ordinal)
                || selector.Contains(".active", StringComparison.Ordinal)
                || selector.Contains(":checked", StringComparison.Ordinal)
                || selector.Contains(":focus", StringComparison.Ordinal);

        static void CheckTemplateSpanTrap(string source, System.Xml.Linq.XDocument doc, List<string> violations)
        {
            foreach (var style in doc.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                var selector = (string?)style.Attribute("Selector") ?? string.Empty;
                if (!selector.Contains("PART_RowsPresenter", StringComparison.Ordinal))
                {
                    continue;
                }
                foreach (var setter in style.Elements().Where(e => e.Name.LocalName == "Setter"))
                {
                    var prop = (string?)setter.Attribute("Property") ?? string.Empty;
                    if (prop is "Grid.RowSpan" or "Grid.ColumnSpan")
                    {
                        violations.Add($"{source}: Style '{selector}' sets {prop}, which cannot override Semi's template-local attribute (use V2FluxGridUtils.InstallNonOverlappingScrollBars).");
                    }
                }
            }
        }

        static Dictionary<string, HashSet<(string Prop, string Selector)>> CollectClassStateSetters(System.Xml.Linq.XDocument doc)
        {
            var result = new Dictionary<string, HashSet<(string, string)>>(StringComparer.Ordinal);
            foreach (var style in doc.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                var selector = (string?)style.Attribute("Selector") ?? string.Empty;
                if (selector.Contains(' ') || selector.Contains("/template/", StringComparison.Ordinal) || !IsStateSelector(selector))
                {
                    continue;
                }
                foreach (Match m in Regex.Matches(selector, @"\.(v2f-[a-zA-Z0-9_-]+)"))
                {
                    var cls = m.Groups[1].Value;
                    if (!result.TryGetValue(cls, out var set))
                    {
                        set = [];
                        result[cls] = set;
                    }
                    foreach (var setter in style.Elements().Where(e => e.Name.LocalName == "Setter"))
                    {
                        var prop = (string?)setter.Attribute("Property");
                        if (!string.IsNullOrEmpty(prop))
                        {
                            set.Add((prop, selector));
                        }
                    }
                }
            }
            return result;
        }

        CheckTemplateSpanTrap("Assets/V2FluxStyles.axaml", globalDoc, violations);
        var globalStateSetters = CollectClassStateSetters(globalDoc);

        foreach (var file in Directory.EnumerateFiles(viewsRoot, "*.axaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            var doc = System.Xml.Linq.XDocument.Load(file);
            CheckTemplateSpanTrap(rel, doc, violations);

            var byName = new Dictionary<string, System.Xml.Linq.XElement>(StringComparer.Ordinal);
            foreach (var el in doc.Descendants())
            {
                var name = (string?)el.Attribute(xns + "Name") ?? (string?)el.Attribute("Name");
                if (!string.IsNullOrEmpty(name))
                {
                    byName[name] = el;
                }
            }

            foreach (var style in doc.Descendants().Where(e => e.Name.LocalName == "Style"))
            {
                var selector = (string?)style.Attribute("Selector") ?? string.Empty;
                if (selector.Contains(' ') || selector.Contains("/template/", StringComparison.Ordinal))
                {
                    continue;
                }
                var idMatch = Regex.Match(selector, @"#([A-Za-z0-9_]+)");
                if (!idMatch.Success || !byName.TryGetValue(idMatch.Groups[1].Value, out var target))
                {
                    continue;
                }
                foreach (var setter in style.Elements().Where(e => e.Name.LocalName == "Setter"))
                {
                    var prop = (string?)setter.Attribute("Property") ?? string.Empty;
                    if (!string.IsNullOrEmpty(prop) && target.Attribute(prop) is not null)
                    {
                        violations.Add($"{rel}: #{idMatch.Groups[1].Value} sets local {prop} shadowing Style '{selector}'.");
                    }
                }
            }

            var localStateSetters = CollectClassStateSetters(doc);
            foreach (var el in doc.Descendants())
            {
                var classes = ((string?)el.Attribute("Classes"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (classes is null)
                {
                    continue;
                }
                foreach (var cls in classes.Where(c => c.StartsWith("v2f-", StringComparison.Ordinal)))
                {
                    var candidates = Enumerable.Empty<(string Prop, string Selector)>();
                    if (globalStateSetters.TryGetValue(cls, out var g)) candidates = candidates.Concat(g);
                    if (localStateSetters.TryGetValue(cls, out var l)) candidates = candidates.Concat(l);

                    foreach (var (prop, selector) in candidates)
                    {
                        if (el.Attribute(prop) is not null)
                        {
                            violations.Add($"{rel}: <{el.Name.LocalName} Classes=\"{string.Join(' ', classes)}\"> sets local {prop} shadowing state Style '{selector}'.");
                        }
                    }
                }
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task OwnedViewsHaveNoAsyncVoidHandlers()
    {
        var root = DesktopRoot();
        var viewsDir = Path.Combine(root, "Views");
        var files = Directory.EnumerateFiles(Path.Combine(viewsDir, "V2Flux"), "*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "Common"), "V2Flux*.cs"))
            .Concat(Directory.EnumerateFiles(viewsDir, "*.cs"));

        var asyncVoidPattern = new Regex(@"\basync\s+void\b", RegexOptions.CultureInvariant);
        var violations = new List<string>();
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }
                if (!asyncVoidPattern.IsMatch(line))
                {
                    continue;
                }
                // Avalonia window lifecycle override is intentionally allowed when wrapped in try/catch.
                if (file.EndsWith("MainWindow.axaml.cs", StringComparison.Ordinal)
                    && line.Contains("override async void OnClosing", StringComparison.Ordinal))
                {
                    continue;
                }
                violations.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {trimmed}");
            }
        }

        await Assert.That(violations).IsEmpty();
    }

    [Test]
    public async Task NoHardcodedCyrillicStringsInLocalizedCode()
    {
        var desktopRoot = DesktopRoot();
        var v2RayNRoot = Path.GetFullPath(Path.Combine(desktopRoot, ".."));
        var v2FluxRoot = Path.Combine(v2RayNRoot, "V2Flux");
        var serviceLibV2FluxRoot = Path.Combine(v2RayNRoot, "ServiceLib", "V2Flux");

        // Strict zero-violation scope: UI code, Guard, and OS firewall guards.
        var strictFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(desktopRoot, "Views", "V2Flux"), "*.cs"))
        {
            strictFiles.Add(Path.GetFullPath(file));
        }
        foreach (var file in Directory.EnumerateFiles(Path.Combine(desktopRoot, "Common"), "*.cs"))
        {
            strictFiles.Add(Path.GetFullPath(file));
        }
        strictFiles.Add(Path.GetFullPath(Path.Combine(desktopRoot, "App.axaml.cs")));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(v2FluxRoot, "Guard"), "*.cs"))
        {
            strictFiles.Add(Path.GetFullPath(file));
        }
        foreach (var name in new[] { "WindowsWfpGuard.cs", "WindowsWfpNetEventMonitor.cs", "LinuxNftablesGuard.cs", "MacOsPfGuard.cs", "EgressGuard.cs" })
        {
            strictFiles.Add(Path.GetFullPath(Path.Combine(v2FluxRoot, "KillSwitch", name)));
        }

        // Ratchet allowlist for pre-existing legacy Russian-message files outside the strict scope.
        // Do NOT add new files here – localize new user-facing strings via V2FluxStrings.resx / Strings.*.axaml.
        var legacyAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ServiceLib/V2Flux/Application/ConnectionService.cs",
            "ServiceLib/V2Flux/Application/LocalGuiArchiveUpdate.cs",
            "ServiceLib/V2Flux/ManagedSubscriptionDownload.cs",
            "ServiceLib/V2Flux/Runtime/CoreConfigValidator.cs",
            "ServiceLib/V2Flux/Runtime/CoreHealth.cs",
            "ServiceLib/V2Flux/Runtime/CoreManager.FullStart.cs",
            "ServiceLib/V2Flux/Runtime/CoreManager.HotSwitch.cs",
            "ServiceLib/V2Flux/Runtime/CoreManager.Launch.cs",
            "ServiceLib/V2Flux/SubscriptionExpiryReminder.cs",
            "ServiceLib/V2Flux/SubscriptionHeaderParser.cs",
            "ServiceLib/V2Flux/V2FluxProcessKiller.cs",
            "ServiceLib/V2Flux/V2FluxTrafficSampler.cs",
            "V2Flux/Integration/ConfigViewService.cs",
            "V2Flux/KillSwitch/GuardCoordinator.cs",
        };

        var filesToCheck = new SortedSet<string>(strictFiles, StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(v2FluxRoot, "*.cs", SearchOption.AllDirectories)
                     .Concat(Directory.EnumerateFiles(serviceLibV2FluxRoot, "*.cs", SearchOption.AllDirectories)))
        {
            var full = Path.GetFullPath(file);
            var normalized = full.Replace('\\', '/');
            if (normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            filesToCheck.Add(full);
        }

        var commentPattern = new Regex(@"//[^\r\n]*|/\*[\s\S]*?\*/", RegexOptions.CultureInvariant);
        var stringLiteralPattern = new Regex(@"""(?:\\.|[^""\\])*""", RegexOptions.CultureInvariant);
        var cyrillicPattern = new Regex(@"[\u0400-\u04FF]", RegexOptions.CultureInvariant);

        var violations = new List<string>();
        foreach (var file in filesToCheck)
        {
            var rel = Path.GetRelativePath(v2RayNRoot, file).Replace('\\', '/');
            if (!strictFiles.Contains(file) && legacyAllowlist.Contains(rel))
            {
                continue;
            }

            var text = await File.ReadAllTextAsync(file);
            var stripped = commentPattern.Replace(text, m => new string(' ', m.Length));
            foreach (Match strMatch in stringLiteralPattern.Matches(stripped))
            {
                if (cyrillicPattern.IsMatch(strMatch.Value))
                {
                    var line = stripped[..strMatch.Index].Count(c => c == '\n') + 1;
                    violations.Add($"{rel}:{line}: {strMatch.Value}");
                }
            }
        }

        await Assert.That(violations).IsEmpty();
    }
}
