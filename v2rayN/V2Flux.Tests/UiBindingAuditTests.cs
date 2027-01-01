using System.Xml.Linq;
using System.Text;
using System.Text.RegularExpressions;
using ServiceLib.V2Flux;
using ServiceLib.Enums;
using ServiceLib.Models.Entities;
using ServiceLib.Models.Dto;

namespace V2Flux.Tests;

public class UiBindingAuditTests
{
    internal static string DesktopRoot()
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

        var russian = Desktop("ru");
        await Assert.That(russian.Count).IsGreaterThan(0);
        foreach (var (ru, en) in new[] { (russian, Desktop("en")), (Messages(".ru"), Messages("")) })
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

        var root = DesktopRoot();
        var views = Path.Combine(root, "Views");
        var missing = new List<string>();
        var resource = new Regex(@"\{DynamicResource\s+(V2F_\w+)\}");
        var call = new Regex(@"\b(?:Loc|V2FluxLocalization)\.(?:Get|Format)\s*\(\s*""(V2F_\w+)""");
        foreach (var file in Directory.EnumerateFiles(views, "*.axaml")
            .Concat(Directory.EnumerateFiles(Path.Combine(views, "V2Flux"), "*.axaml"))
            .Concat(UiArchitectureGuardTests.CodeFiles(root)))
        {
            var regex = file.EndsWith(".cs", StringComparison.Ordinal) ? call : resource;
            foreach (Match match in regex.Matches(await File.ReadAllTextAsync(file)))
            {
                var key = match.Groups[1].Value;
                if (!russian.ContainsKey(key)) missing.Add($"{Path.GetFileName(file)}: {key}");
            }
        }
        await Assert.That(missing).IsEmpty();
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

        var hexRegex = new Regex(@"#[0-9A-Fa-f]{3,8}\b");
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
        var csFiles = Directory.GetFiles(Path.Combine(root, "Views"), "*.cs", SearchOption.AllDirectories);
        var bindRegex = new Regex(@"\bthis\.(?:BindCommand|Bind|OneWayBind)\s*\([^;]+?,\s*v\s*=>\s*v\.([A-Za-z_][A-Za-z0-9_]*)\b");
        var missing = new List<string>();

        foreach (var csFile in csFiles)
        {
            var axamlFile = Path.Combine(Path.GetDirectoryName(csFile)!, Path.GetFileName(csFile).Split('.')[0] + ".axaml");
            if (!File.Exists(axamlFile))
            {
                continue;
            }
            var csLines = await File.ReadAllLinesAsync(csFile);
            var csText = string.Join("\n", csLines.Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
            var names = XDocument.Load(axamlFile).Descendants().Attributes()
                .Where(a => a.Name.LocalName == "Name").Select(a => a.Value).ToHashSet(StringComparer.Ordinal);
            foreach (Match m in bindRegex.Matches(csText))
            {
                var controlName = m.Groups[1].Value;
                if (!names.Contains(controlName))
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

        var brush = new Regex(@"\b(?:ResolveBrush\s*\(\s*|V2FluxBrushes\.Resolve\s*\([^,]+,\s*)""(V2Flux\w+)""");
        foreach (var file in UiArchitectureGuardTests.CodeFiles(root))
        {
            foreach (Match match in brush.Matches(await File.ReadAllTextAsync(file)))
                tokens.Add(match.Groups[1].Value);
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
        await Assert.That(meta.HasUserInfo).IsTrue();
        await Assert.That(SubscriptionHeaderParser.HasTrafficInfo(meta)).IsTrue();
        await Assert.That(SubscriptionHeaderParser.FormatQuota(meta)).IsEqualTo("4 / 10 ГБ");
    }

    [Test]
    public async Task SubscriptionHeaderParserParsesSubHttpSampleAndUnlimitedUserInfoAndFormatsBytes()
    {
        var sample = SubscriptionHeaderParser.Parse(
            new Dictionary<string, string>
            {
                ["Subscription-Userinfo"] = "upload=0; download=3271855688; total=10737418240; expire=1798950600",
            });
        await Assert.That(sample.HasUserInfo).IsTrue();
        await Assert.That(SubscriptionHeaderParser.HasAnyData(sample)).IsTrue();
        await Assert.That(SubscriptionHeaderParser.HasTrafficInfo(sample)).IsTrue();
        await Assert.That(sample.UploadBytes).IsEqualTo(0L);
        await Assert.That(sample.DownloadBytes).IsEqualTo(3_271_855_688L);
        await Assert.That(sample.TotalBytes).IsEqualTo(10_737_418_240L);
        await Assert.That(sample.ExpireUnixSeconds).IsEqualTo(1_798_950_600L);

        var unlimited = SubscriptionHeaderParser.Parse(
            new Dictionary<string, string>
            {
                ["Subscription-Userinfo"] = "upload=0; download=3271855688; total=0",
            });
        await Assert.That(unlimited.HasUserInfo).IsTrue();
        await Assert.That(SubscriptionHeaderParser.HasAnyData(unlimited)).IsTrue();
        await Assert.That(SubscriptionHeaderParser.HasTrafficInfo(unlimited)).IsTrue();
        await Assert.That(unlimited.TotalBytes).IsEqualTo(0L);
        await Assert.That(unlimited.DownloadBytes).IsEqualTo(3_271_855_688L);

        await Assert.That(SubscriptionHeaderParser.FormatBytes(-5, "B", "KB", "MB", "GB", "TB")).IsEqualTo("0 B");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(512, "B", "KB", "MB", "GB", "TB")).IsEqualTo("512 B");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(2048, "B", "KB", "MB", "GB", "TB")).IsEqualTo("2 KB");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(5 * 1024L * 1024L, "B", "KB", "MB", "GB", "TB")).IsEqualTo("5 MB");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(3_271_855_688L, "B", "KB", "MB", "GB", "TB")).IsEqualTo("3.05 GB");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(10_737_418_240L, "B", "KB", "MB", "GB", "TB")).IsEqualTo("10 GB");
        await Assert.That(SubscriptionHeaderParser.FormatBytes(2L * 1024L * 1024L * 1024L * 1024L, "B", "KB", "MB", "GB", "TB")).IsEqualTo("2 TB");

        var expireOnly = SubscriptionHeaderParser.Parse(
            new Dictionary<string, string>
            {
                ["Subscription-Userinfo"] = "expire=1798950600",
            });
        await Assert.That(expireOnly.ExpireUnixSeconds).IsEqualTo(1_798_950_600L);
        await Assert.That(SubscriptionHeaderParser.HasAnyData(expireOnly)).IsTrue();
        await Assert.That(expireOnly.HasUserInfo).IsFalse();
        await Assert.That(SubscriptionHeaderParser.HasTrafficInfo(expireOnly)).IsFalse();

        var v2FluxItem = new ServiceLib.Models.Configs.V2FluxItem();
        await Assert.That(v2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode()).IsEqualTo("sub_card");
        v2FluxItem.SubscriptionTrafficDisplayMode = "both";
        await Assert.That(v2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode()).IsEqualTo("both");
        v2FluxItem.SubscriptionTrafficDisplayMode = "invalid_value";
        await Assert.That(v2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode()).IsEqualTo("sub_card");
        v2FluxItem.SubscriptionTrafficDisplayMode = "";
        await Assert.That(v2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode()).IsEqualTo("sub_card");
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
    public async Task ImportRejectsIncompatibleCore()
    {
        var item = new SubItem { IsV2FluxManaged = true, CustomCoreType = ECoreType.mihomo };
        await Assert.That(await ManagedSubscriptionImport.ReplaceAsync("{}", item)).IsEqualTo(-1);
    }

    [Test]
    public async Task PingUsesPersistedManagedStateAndDeduplicatesSelection()
    {
        List<ServerTestItem> selected = [];
        var stored = new ProfileItem { IndexId = "a", IsV2FluxManaged = true };
        await V2FluxManagedSpeedtest.AppendManagedItemsAsync(ESpeedActionType.Realping,
            [new() { IndexId = "a" }, new() { IndexId = "a" }, new() { IndexId = "b", IsV2FluxManaged = true }],
            selected, ids => Task.FromResult(new Dictionary<string, ProfileItem>
            {
                ["a"] = stored, ["b"] = new() { IndexId = "b" }
            }));
        await Assert.That(selected.Count).IsEqualTo(1);
        await Assert.That(ReferenceEquals(stored, selected[0].Profile)).IsTrue();
    }

    [Test]
    public async Task SettingsAndHomeExposeExpectedControlsAndCommands()
    {
        var root = DesktopRoot();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        XDocument View(string name) => XDocument.Load(Path.Combine(root, "Views", name + ".axaml"));
        var settings = View("V2Flux/V2FluxSettingsView");
        var home = View("V2Flux/V2FluxHomeView");
        var main = View("MainWindow");
        var names = settings.Descendants().Attributes(x + "Name").Select(a => a.Value).ToHashSet();
        string[] requiredControls =
        [
            "togEnableStatistics", "togDisplayRealTimeSpeed", "togAutoHideStartup",
            "togKeepOlderDedupl", "togEnableDragDropSort", "txtGeoAutoUpdateInterval",
            "txtSubConvertUrl", "cmbTunMtu", "cmbTunIcmp", "togEnableLegacyProtect",
            "txtTunIpv4", "txtTunIpv6", "txtMixedConcurrency", "txtUdpTestTarget", "txtIpApiUrl"
        ];
        var missingControls = requiredControls.Concat(["txtLocalPort", "cmbLogLevel", "togEnableFragment",
            "lstCoreTypes", "btnCopyProxyCmd"]).Except(names).ToList();
        await Assert.That(missingControls).IsEmpty();
        await Assert.That(main.Descendants().Any(e => (string?)e.Attribute("Text") == "{DynamicResource V2F_S412}")).IsTrue();
        var ru = XDocument.Load(Path.Combine(root, "Assets", "Localization", "Strings.ru.axaml"));
        var en = XDocument.Load(Path.Combine(root, "Assets", "Localization", "Strings.en.axaml"));
        await Assert.That(ru.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "V2F_S412").Value).IsEqualTo("Перезапуск служб");
        await Assert.That(ru.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "V2F_S224").Value).DoesNotContain("sub-http.txt");
        await Assert.That(en.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "V2F_S224").Value).DoesNotContain("sub-http.txt");
        await Assert.That(typeof(ServiceLib.Manager.ProfileExManager).GetMethod("ClearAllTestResultsAsync")).IsNotNull();
        await Assert.That(typeof(ServiceLib.ViewModels.ProfilesViewModel).GetMethod("ClearAllTestResultsAsync")).IsNotNull();
        await Assert.That(main.Descendants().Any(e => (string?)e.Attribute(x + "Name") == "btnMoreMenu")).IsFalse();
        await Assert.That(home.Descendants().Any(e => (string?)e.Attribute("Content") == "⋯"
            && (string?)e.Attribute("Click") == "BtnRowActions_Click")).IsTrue();
        await Assert.That(home.Descendants().Any(e => (string?)e.Attribute(x + "Name") == "btnBannerDiag")).IsFalse();

        foreach (var (name, command) in new[] { ("btnPingAll", "FastRealPingCmd"), ("btnCancelSpeedtest", "CancelSpeedtestCmd") })
        {
            var button = home.Descendants().Single(e => (string?)e.Attribute(x + "Name") == name);
            await Assert.That((string?)button.Attribute("Command")).IsEqualTo("{Binding ProfilesViewModel." + command + "}");
            await Assert.That(button.Attribute("Click")).IsNull();
        }
    }
}
