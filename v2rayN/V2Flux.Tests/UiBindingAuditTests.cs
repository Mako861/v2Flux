using System.Xml.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

public class UiBindingAuditTests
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
    public async Task LocalizedResourcesHaveMatchingKeysAndFormatArguments()
    {
        var folder = Path.Combine(DesktopRoot(), "Assets", "Localization");
        var service = Path.Combine(DesktopRoot(), "..", "ServiceLib", "V2Flux", "Resx");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        Dictionary<string, string> Desktop(string language) =>
            XDocument.Load(Path.Combine(folder, $"Strings.{language}.axaml")).Root!.Elements()
                .ToDictionary(el => el.Attribute(x + "Key")!.Value, el => el.Value);
        Dictionary<string, string> Messages(string suffix) =>
            XDocument.Load(Path.Combine(service, $"V2FluxStrings{suffix}.resx")).Root!.Elements("data")
                .ToDictionary(el => el.Attribute("name")!.Value, el => el.Element("value")!.Value);
        static string Args(string text) => string.Join(",", Regex.Matches(text, @"\{\d+[^}]*\}")
            .Select(match => match.Value).Order());

        foreach (var (ru, en) in new[] { (Desktop("ru"), Desktop("en")), (Messages(".ru"), Messages("")) })
        {
            await Assert.That(ru.Keys.Order().SequenceEqual(en.Keys.Order())).IsTrue();
            foreach (var (key, value) in ru)
            {
                if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(en[key]) || Args(value) != Args(en[key]))
                {
                    throw new InvalidOperationException($"Missing translation or mismatched placeholders for {key}.");
                }
            }
        }
    }

    [Test]
    public async Task V2FluxViewsHaveNoHardcodedHexColors()
    {
        var root = DesktopRoot();
        var targets = Directory.GetFiles(Path.Combine(root, "Views", "V2Flux"), "*.axaml")
            .Concat([
                Path.Combine(root, "Views", "MainWindow.axaml"),
                Path.Combine(root, "Views", "CheckUpdateView.axaml"),
                Path.Combine(root, "Views", "FirstRunLanguageWindow.axaml"),
                Path.Combine(root, "Views", "SubscriptionModeWindow.axaml"),
            ]);

        var hexRegex = new Regex(@"#[0-9A-Fa-f]{6}([0-9A-Fa-f]{2})?\b");
        var violations = new List<string>();
        foreach (var file in targets)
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
    public async Task V2FluxViewsUseCompileBindingsWhereSupported()
    {
        var root = DesktopRoot();
        string[] files =
        [
            Path.Combine(root, "Views", "MainWindow.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxHomeView.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxSettingsView.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxHelpView.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxMonitoringView.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxServerActionsWindow.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxServerListActionsWindow.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxPickPathRuleWindow.axaml"),
            Path.Combine(root, "Views", "V2Flux", "V2FluxExpiryReminderWindow.axaml"),
        ];

        foreach (var file in files)
        {
            var text = await File.ReadAllTextAsync(file);
            await Assert.That(text.Contains("x:CompileBindings=\"True\"", StringComparison.Ordinal)).IsTrue();
        }
    }

    [Test]
    public async Task MainWindowRegistersAllCriticalStatusBarLifecycleHooks()
    {
        var cs = await File.ReadAllTextAsync(Path.Combine(DesktopRoot(), "Views", "MainWindow.axaml.cs"));
        string[] requiredHooks =
        [
            "PasswordInputInteraction",
            "ShowYesNoInteraction",
            "SetClipboardDataInteraction",
            "DispatcherRefreshIconInteraction",
            "MarkTunPreflightReady",
            "RefreshHealth",
        ];

        var missing = requiredHooks.Where(h => !cs.Contains(h, StringComparison.Ordinal)).ToList();
        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task AllReactiveUiBoundTargetsExistInPairedAxaml()
    {
        var root = DesktopRoot();
        var csFiles = Directory.GetFiles(Path.Combine(root, "Views"), "*.axaml.cs", SearchOption.AllDirectories);
        var bindRegex = new Regex(@"\bthis\.(?:BindCommand|Bind|OneWayBind)\s*\([^;]+?,\s*v\s*=>\s*v\.([A-Za-z_][A-Za-z0-9_]*)\b");
        var missing = new List<string>();

        foreach (var csFile in csFiles)
        {
            var axamlFile = csFile[..^3];
            if (!File.Exists(axamlFile))
            {
                continue;
            }
            var csLines = await File.ReadAllLinesAsync(csFile);
            var csText = string.Join("\n", csLines.Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            var axamlText = await File.ReadAllTextAsync(axamlFile);
            foreach (Match m in bindRegex.Matches(csText))
            {
                var controlName = m.Groups[1].Value;
                if (!axamlText.Contains($"x:Name=\"{controlName}\"", StringComparison.Ordinal)
                    && !axamlText.Contains($"Name=\"{controlName}\"", StringComparison.Ordinal))
                {
                    missing.Add($"{Path.GetFileName(csFile)} -> missing x:Name=\"{controlName}\"");
                }
            }
        }

        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task AllMainWindowCommandsRemainReachableAcrossNewShell()
    {
        var root = DesktopRoot();
        var combined = string.Join("\n",
            await File.ReadAllTextAsync(Path.Combine(root, "Views", "MainWindow.axaml.cs")),
            await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxHomeView.axaml.cs")),
            await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxRulesView.axaml.cs")),
            await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxSettingsView.axaml.cs")));

        string[] requiredCommands =
        [
            "AddVlessServerCmd", "AddVmessServerCmd", "AddShadowsocksServerCmd", "AddTrojanServerCmd",
            "AddHysteria2ServerCmd", "AddTuicServerCmd", "AddWireguardServerCmd", "AddAnytlsServerCmd",
            "AddNaiveServerCmd", "AddMasqueServerCmd", "AddSocksServerCmd", "AddHttpServerCmd",
            "AddCustomServerCmd", "AddCustomOutboundServerCmd", "AddPolicyGroupServerCmd", "AddProxyChainServerCmd",
            "AddServerViaClipboardCmd", "AddServerViaScanCmd", "AddServerViaImageCmd",
            "SubSettingCmd", "SubGroupUpdateCmd", "SubGroupUpdateViaProxyCmd",
            "OptionSettingCmd", "RoutingSettingCmd", "DNSSettingCmd", "GlobalHotkeySettingCmd",
            "RebootAsAdminCmd", "ClearServerStatisticsCmd", "OpenTheFileLocationCmd",
            "RegionalPresetDefaultCmd", "RegionalPresetRussiaCmd", "RegionalPresetIranCmd",
            "ReloadCmd"
        ];

        var missing = requiredCommands.Where(cmd => !combined.Contains(cmd, StringComparison.Ordinal)).ToList();
        await Assert.That(missing).IsEmpty();
    }

    [Test]
    public async Task AllV2FluxDynamicResourceTokensAreDefinedInStylesAndTheme()
    {
        var root = DesktopRoot();
        var stylesText = await File.ReadAllTextAsync(Path.Combine(root, "Assets", "V2FluxStyles.axaml"));
        var themeText = await File.ReadAllTextAsync(Path.Combine(root, "Common", "V2FluxTheme.cs"));

        var tokenRegex = new Regex(@"\{DynamicResource\s+(V2Flux[A-Za-z0-9_]+)\}");
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (var axamlFile in Directory.GetFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            var text = await File.ReadAllTextAsync(axamlFile);
            foreach (Match m in tokenRegex.Matches(text))
            {
                tokens.Add(m.Groups[1].Value);
            }
        }

        await Assert.That(tokens.Count).IsGreaterThan(0);

        var missingInStyles = tokens.Where(t => !stylesText.Contains($"x:Key=\"{t}\"", StringComparison.Ordinal)).ToList();
        var missingInTheme = tokens.Where(t => !themeText.Contains($"\"{t}\"", StringComparison.Ordinal)).ToList();

        await Assert.That(missingInStyles).IsEmpty();
        await Assert.That(missingInTheme).IsEmpty();
    }

    [Test]
    public async Task SubscriptionHeaderParserDecodesMetadataAndIgnoresXrayTunMtu()
    {
        var titleB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Мой VPN"));
        var announceB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes("Плановое обновление в 03:00 UTC"));

        var headers = new Dictionary<string, string>
        {
            ["Profile-Title"] = $"base64:{titleB64}",
            ["Announce"] = $"base64:{announceB64}",
            ["Profile-Web-Page-Url"] = " https://example.com/cabinet ",
            ["Support-Url"] = "https://t.me/support_bot",
            ["Profile-Update-Interval"] = "6",
            ["Subscription-Userinfo"] = "upload=1073741824; download=3221225472; total=10737418240; expire=1800000000",
            ["Xray-Tun-Mtu"] = "1280",
        };

        var meta = SubscriptionHeaderParser.Parse(headers);

        await Assert.That(meta.ProfileTitle).IsEqualTo("Мой VPN");
        await Assert.That(meta.Announce).IsEqualTo("Плановое обновление в 03:00 UTC");
        await Assert.That(meta.WebPageUrl).IsEqualTo("https://example.com/cabinet");
        await Assert.That(meta.SupportUrl).IsEqualTo("https://t.me/support_bot");
        await Assert.That(meta.UpdateIntervalHours).IsEqualTo(6);
        await Assert.That(SubscriptionHeaderParser.ResolveAutoUpdateIntervalMinutes(meta)).IsEqualTo(360);
        await Assert.That(meta.UploadBytes).IsEqualTo(1_073_741_824L);
        await Assert.That(meta.DownloadBytes).IsEqualTo(3_221_225_472L);
        await Assert.That(meta.TotalBytes).IsEqualTo(10_737_418_240L);
        await Assert.That(meta.ExpireUnixSeconds).IsEqualTo(1_800_000_000L);
        await Assert.That(SubscriptionHeaderParser.FormatQuota(meta)).IsEqualTo("4 / 10 ГБ");
    }

    [Test]
    public async Task SubscriptionHeaderParserHasAnyDataReturnsFalseForEmptyOrUnsupportedOnly()
    {
        var empty = SubscriptionHeaderParser.Parse([]);
        await Assert.That(SubscriptionHeaderParser.HasAnyData(empty)).IsFalse();

        var unsupportedOnly = SubscriptionHeaderParser.Parse(
            new Dictionary<string, string> { ["Xray-Tun-Mtu"] = "1280" });
        await Assert.That(SubscriptionHeaderParser.HasAnyData(unsupportedOnly)).IsFalse();

        var withSupport = SubscriptionHeaderParser.Parse(
            new Dictionary<string, string> { ["Support-Url"] = "https://t.me/s" });
        await Assert.That(SubscriptionHeaderParser.HasAnyData(withSupport)).IsTrue();
    }

    [Test]
    public async Task FirstRunSubscriptionSetupSetsXrayCoreTypeAndAutoSwitches()
    {
        var cs = await File.ReadAllTextAsync(Path.Combine(DesktopRoot(), "Views", "FirstRunLanguageWindow.axaml.cs"));
        await Assert.That(cs.Contains("CustomCoreType = ECoreType.Xray", StringComparison.Ordinal)).IsTrue();
        await Assert.That(cs.Contains("config.SubIndexId =", StringComparison.Ordinal)).IsTrue();
        await Assert.That(cs.Contains("AddedSubscriptionId =", StringComparison.Ordinal)).IsTrue();

        var dbCs = await File.ReadAllTextAsync(
            Path.Combine(DesktopRoot(), "..", "ServiceLib", "Handler", "Data", "ConfigDbHandler.cs"));
        await Assert.That(dbCs.Contains("item.CustomCoreType ??= ECoreType.Xray;", StringComparison.Ordinal)).IsTrue();

        var importCs = await File.ReadAllTextAsync(
            Path.Combine(DesktopRoot(), "..", "ServiceLib", "V2Flux", "ManagedSubscriptionImport.cs"));
        await Assert.That(importCs.Contains("subscription.CustomCoreType is not null && subscription.CustomCoreType != ECoreType.Xray", StringComparison.Ordinal)).IsTrue();
    }

    [Test]
    public async Task RestoredSettingsReloadLabelRowIconAndPingDbResolutionPresent()
    {
        var root = DesktopRoot();
        var settingsAxaml = await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxSettingsView.axaml"));
        string[] requiredControls =
        [
            "togEnableStatistics", "togDisplayRealTimeSpeed", "togAutoHideStartup",
            "togKeepOlderDedupl", "togEnableDragDropSort", "txtGeoAutoUpdateInterval",
            "txtSubConvertUrl", "cmbTunMtu", "cmbTunIcmp", "togEnableLegacyProtect",
            "txtTunIpv4", "txtTunIpv6", "txtMixedConcurrency", "txtUdpTestTarget", "txtIpApiUrl"
        ];
        var missingControls = requiredControls.Where(c => !settingsAxaml.Contains($"x:Name=\"{c}\"", StringComparison.Ordinal)).ToList();
        await Assert.That(missingControls).IsEmpty();

        var mainAxaml = await File.ReadAllTextAsync(Path.Combine(root, "Views", "MainWindow.axaml"));
        var ruStrings = await File.ReadAllTextAsync(Path.Combine(root, "Assets", "Localization", "Strings.ru.axaml"));
        await Assert.That(mainAxaml.Contains("Text=\"{DynamicResource V2F_S412}\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(ruStrings.Contains("x:Key=\"V2F_S412\">Перезапуск служб<", StringComparison.Ordinal)).IsTrue();
        await Assert.That(mainAxaml.Contains("x:Name=\"btnMoreMenu\"", StringComparison.Ordinal)).IsFalse();
        await Assert.That(settingsAxaml.Contains("x:Name=\"btnCopyProxyCmd\"", StringComparison.Ordinal)).IsTrue();

        var homeAxaml = await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxHomeView.axaml"));
        await Assert.That(homeAxaml.Contains("Click=\"BtnRowActions_Click\"\n                                            Content=\"⋯\"", StringComparison.Ordinal)
            || homeAxaml.Contains("Content=\"⋯\"", StringComparison.Ordinal)).IsTrue();
        await Assert.That(homeAxaml.Contains("x:Name=\"btnBannerDiag\"", StringComparison.Ordinal)).IsFalse();

        string[] wave2Controls = ["txtLocalPort", "cmbLogLevel", "togEnableFragment", "lstCoreTypes"];
        var missingWave2 = wave2Controls.Where(c => !settingsAxaml.Contains($"x:Name=\"{c}\"", StringComparison.Ordinal)).ToList();
        await Assert.That(missingWave2).IsEmpty();

        var speedCs = await File.ReadAllTextAsync(
            Path.Combine(root, "..", "ServiceLib", "Services", "SpeedtestService.cs"));
        await Assert.That(speedCs.Contains("V2FluxManagedSpeedtest.AppendManagedItemsAsync", StringComparison.Ordinal)).IsTrue();

        var managedSpeedCs = await File.ReadAllTextAsync(
            Path.Combine(root, "..", "ServiceLib", "V2Flux", "V2FluxManagedSpeedtest.cs"));
        var idxMap = managedSpeedCs.IndexOf("GetProfileItemsByIndexIdsAsMap(ids)", StringComparison.Ordinal);
        var idxManaged = managedSpeedCs.IndexOf("ManagedProfilePolicy.IsManagedProfile(profile)", StringComparison.Ordinal);
        await Assert.That(idxMap).IsGreaterThan(-1);
        await Assert.That(idxManaged).IsGreaterThan(idxMap);

        var homeCs = await File.ReadAllTextAsync(Path.Combine(root, "Views", "V2Flux", "V2FluxHomeView.axaml.cs"));
        await Assert.That(homeCs.Contains("mainViewModel.SubscriptionUpdated += OnSubscriptionUpdated;", StringComparison.Ordinal)).IsTrue();
        await Assert.That(homeCs.Contains("mainViewModel.SubscriptionUpdated -= OnSubscriptionUpdated;", StringComparison.Ordinal)).IsTrue();
        foreach (var (name, command) in new[] { ("btnPingAll", "FastRealPingCmd"), ("btnCancelSpeedtest", "CancelSpeedtestCmd") })
        {
            var button = XDocument.Parse(homeAxaml).Descendants().Single(element =>
                (string?)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == name);
            await Assert.That((string?)button.Attribute("Command")).IsEqualTo("{Binding ProfilesViewModel." + command + "}");
            await Assert.That(homeCs.Contains(name + ".Click +=", StringComparison.Ordinal)).IsFalse();
        }
        await Assert.That(homeCs.Contains("TryShowExpiryReminderAsync(updatedSubId)", StringComparison.Ordinal)).IsTrue();
    }
}
