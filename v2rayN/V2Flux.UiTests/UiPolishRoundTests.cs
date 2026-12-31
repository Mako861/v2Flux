using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class UiPolishRoundTests
{
    [Test]
    public async Task MonitoringCountsFollowOnlyTheAttachedView()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var view = new V2FluxMonitoringView();
            var vm = new ServiceLib.ViewModels.ClashConnectionsViewModel();
            var host = new Window { Content = view };
            try
            {
                view.AttachViews(new Border(), new Border(), new Border(), vm);
                host.Show();
                var count = view.FindControl<TextBlock>("txtConnCount")!;
                vm.ConnectionItems.Add(new());
                Dispatcher.UIThread.RunJobs();
                if (count.Text != "1") throw new InvalidOperationException("Missing attached notification.");
                host.Content = null;
                vm.ConnectionItems.Clear();
                Dispatcher.UIThread.RunJobs();
                if (count.Text != "1") throw new InvalidOperationException("Detached counter updated.");
                host.Content = view;
                Dispatcher.UIThread.RunJobs();
                if (count.Text != "0") throw new InvalidOperationException("Reattached counter is stale.");
            }
            finally { host.Close(); }
        });
    }

    [Test]
    public async Task ConnectedTimerPreservesStartWhileCoreStillRunningAndClearsWhenStopped()
    {
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
        var now = DateTimeOffset.UtcNow;

        // Connected keeps existing start time or initializes it.
        await Assert.That(V2FluxHomeState.ResolveConnectedSince(null, isConnected: true, isCoreRunning: true, now)).IsEqualTo(now);
        await Assert.That(V2FluxHomeState.ResolveConnectedSince(t0, isConnected: true, isCoreRunning: true, now)).IsEqualTo(t0);

        // User tapped disable TUN and is viewing / cancelled the confirm dialog (core still running).
        await Assert.That(V2FluxHomeState.ResolveConnectedSince(t0, isConnected: false, isCoreRunning: true, now)).IsEqualTo(t0);

        // Core actually stopped -> reset timer.
        await Assert.That(V2FluxHomeState.ResolveConnectedSince(t0, isConnected: false, isCoreRunning: false, now)).IsNull();
    }

    [Test]
    public async Task TextBoxClearHelperAttachesClearsAndSkipsUnsupportedBoxes()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var tb = new TextBox { Text = string.Empty };
            if (!V2FluxTextBoxClearHelper.Attach(tb) || tb.InnerRightContent is not Button clearBtn)
            {
                throw new InvalidOperationException("Clear button must attach to editable single-line TextBox.");
            }
            if (clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clear button must be hidden when TextBox is empty.");
            }

            tb.Text = "hello";
            Dispatcher.UIThread.RunJobs();
            if (!clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clear button must appear when TextBox has text.");
            }

            clearBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            if (!string.IsNullOrEmpty(tb.Text) || clearBtn.IsVisible)
            {
                throw new InvalidOperationException("Clicking clear button must empty the TextBox and hide itself.");
            }

            if (V2FluxTextBoxClearHelper.Attach(new TextBox { IsReadOnly = true })
                || V2FluxTextBoxClearHelper.Attach(new TextBox { AcceptsReturn = true })
                || V2FluxTextBoxClearHelper.Attach(new TextBox { PasswordChar = '*' }))
            {
                throw new InvalidOperationException("Clear button must skip read-only, multiline, and password TextBoxes.");
            }
        });
    }

    [Test]
    public async Task NewAutofitHelpAndResetNameButtonsExistAcrossViews()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = new V2FluxSettingsView();
            if (settings.FindControl<Button>("btnTunStackHelp") is null)
            {
                throw new InvalidOperationException("V2FluxSettingsView must contain btnTunStackHelp.");
            }

            var rules = new V2FluxRulesView();
            if (rules.FindControl<Button>("btnAutofitRules") is null)
            {
                throw new InvalidOperationException("V2FluxRulesView must contain btnAutofitRules.");
            }

            (Window Window, string ButtonName)[] dialogs =
            [
                (new V2FluxProfileRulesWindow(), "btnAutofitProfileRules"),
                (new V2FluxSubSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxRoutingSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxRoutingRuleSettingWindow(), "btnAutofitColumnWidth"),
                (new V2FluxAddGroupServerWindow(), "btnAutofitColumnWidth"),
                (new V2FluxUserRulesWindow(), "btnAutofitRules"),
                (new V2FluxSubEditWindow(), "btnResetSubName"),
            ];

            foreach (var (window, buttonName) in dialogs)
            {
                try
                {
                    Control scope = window is V2FluxUserRulesWindow rulesWindow ? rulesWindow.Editor : window;
                    if (scope.FindControl<Button>(buttonName) is null)
                    {
                        throw new InvalidOperationException($"{window.GetType().Name} must contain {buttonName}.");
                    }
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Test]
    public async Task StatsPollingStopsWhenTrafficCardOrMinimalModeHidesRealTimeSpeed()
    {
        var cfg = new ServiceLib.Models.Configs.Config
        {
            GuiItem = new() { DisplayRealTimeSpeed = true, EnableStatistics = false },
            V2FluxItem = new() { HideHomeTraffic = false, MinimalHomeMode = false },
        };
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsTrue();

        cfg.V2FluxItem.HideHomeTraffic = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();

        cfg.V2FluxItem.HideHomeTraffic = false;
        cfg.V2FluxItem.MinimalHomeMode = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();

        // When persistent statistics are enabled, polling continues regardless of card visibility.
        cfg.GuiItem.EnableStatistics = true;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsTrue();

        cfg.GuiItem.EnableStatistics = false;
        cfg.GuiItem.DisplayRealTimeSpeed = false;
        cfg.V2FluxItem.MinimalHomeMode = false;
        await Assert.That(ServiceLib.Manager.StatisticsManager.ShouldPollCoreStats(cfg)).IsFalse();
    }

    [Test]
    public async Task HelpPingCardSettingsSearchAndTransparentSecondaryGlowWorkAcrossThemes()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var app = Avalonia.Application.Current!;
            foreach (var theme in new[]
            {
                nameof(ServiceLib.Enums.ETheme.V2Flux),
                nameof(ServiceLib.Enums.ETheme.V2FluxLight),
                nameof(ServiceLib.Enums.ETheme.SimpleGrayDark),
                nameof(ServiceLib.Enums.ETheme.SimpleGrayLight),
                nameof(ServiceLib.Enums.ETheme.Midnight),
                nameof(ServiceLib.Enums.ETheme.Graphite),
            })
            {
                V2FluxTheme.Apply(theme);
                if (!app.TryFindResource("V2FluxHeroGlowSecondaryBrush", app.ActualThemeVariant, out var brushObj)
                    || brushObj is not Avalonia.Media.ISolidColorBrush solid
                    || solid.Color.A != 0)
                {
                    throw new InvalidOperationException($"Theme {theme} must keep V2FluxHeroGlowSecondaryBrush transparent.");
                }
            }
            V2FluxTheme.Apply(nameof(ServiceLib.Enums.ETheme.V2Flux));

            var help = new V2FluxHelpView();
            if (help.FindControl<TextBlock>("txtHelpPingTitle") is null
                || help.FindControl<TextBlock>("txtHelpPingBody") is null
                || help.FindControl<TextBlock>("txtHelpAntiBypassTitle") is null
                || help.FindControl<TextBlock>("txtHelpAntiBypassBody") is null)
            {
                throw new InvalidOperationException("V2FluxHelpView must include the Anti-Bypass and How Ping Works cards.");
            }

            var settings = new V2FluxSettingsView();
            if (settings.FindControl<TextBox>("txtSettingsSearch") is null
                || settings.FindControl<Button>("btnSettingsKsOff") is null
                || settings.FindControl<Button>("btnSettingsKsTunnel") is null
                || settings.FindControl<Button>("btnSettingsKsStrict") is null
                || settings.FindControl<TextBlock>("txtKsModeDesc") is null)
            {
                throw new InvalidOperationException("V2FluxSettingsView must include txtSettingsSearch and the 3-segment Kill Switch selector.");
            }

            var home = new V2FluxHomeView();
            if (home.FindControl<Button>("btnKsOff") is null
                || home.FindControl<Button>("btnKsTunnel") is null
                || home.FindControl<Button>("btnKsStrict") is null
                || home.FindControl<TextBlock>("txtKillSwitchDesc") is null)
            {
                throw new InvalidOperationException("V2FluxHomeView must include the 3-segment Kill Switch selector.");
            }
        });
    }

    [Test]
    public async Task ThemeSwitchNotifiesSameVariantTransitionsAndHomeOrbUsesLiveResources()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var seen = new List<string?>();
            void Handler(string? name) => seen.Add(name);
            V2FluxTheme.ThemeChanged += Handler;
            try
            {
                var home = new V2FluxHomeView();
                var host = new Window { Content = home, Width = 1280, Height = 800 };
                try
                {
                    host.Show();
                    host.UpdateLayout();

                    var ico = home.FindControl<PathIcon>("icoVpnPower")
                        ?? throw new InvalidOperationException("icoVpnPower missing.");
                    var ring = home.FindControl<Avalonia.Controls.Shapes.Ellipse>("orbAccentRing")
                        ?? throw new InvalidOperationException("orbAccentRing missing.");

                    // Assert style-driven DynamicResource bindings react to both class changes and theme switches.
                    string[] cycle =
                    [
                        nameof(ServiceLib.Enums.ETheme.V2Flux),
                        nameof(ServiceLib.Enums.ETheme.Midnight),
                        nameof(ServiceLib.Enums.ETheme.Graphite),
                        nameof(ServiceLib.Enums.ETheme.V2FluxLight),
                        nameof(ServiceLib.Enums.ETheme.SimpleGrayLight),
                        nameof(ServiceLib.Enums.ETheme.V2Flux),
                    ];
                    foreach (var theme in cycle)
                    {
                        V2FluxTheme.Apply(theme);
                        host.UpdateLayout();
                        var app = Avalonia.Application.Current!;

                        ico.Classes.Set("orb-on", false);
                        ring.Classes.Set("orb-on", false);
                        if (!app.TryFindResource("V2FluxTextStrongBrush", app.ActualThemeVariant, out var textStrong)
                            || !ReferenceEquals(ico.Foreground, textStrong))
                        {
                            throw new InvalidOperationException($"Theme {theme}: icoVpnPower (off) did not follow V2FluxTextStrongBrush.");
                        }
                        if (!app.TryFindResource("V2FluxOrbRingBrush", app.ActualThemeVariant, out var offRing)
                            || !ReferenceEquals(ring.Stroke, offRing))
                        {
                            throw new InvalidOperationException($"Theme {theme}: orbAccentRing (off) did not follow V2FluxOrbRingBrush.");
                        }

                        ico.Classes.Set("orb-on", true);
                        ring.Classes.Set("orb-on", true);
                        if (!app.TryFindResource("V2FluxSuccessBrush", app.ActualThemeVariant, out var success)
                            || !ReferenceEquals(ico.Foreground, success))
                        {
                            throw new InvalidOperationException($"Theme {theme}: icoVpnPower (on) did not follow V2FluxSuccessBrush.");
                        }
                        if (!app.TryFindResource("V2FluxOrbOnRingBrush", app.ActualThemeVariant, out var onRing)
                            || !ReferenceEquals(ring.Stroke, onRing))
                        {
                            throw new InvalidOperationException($"Theme {theme}: orbAccentRing (on) did not follow V2FluxOrbOnRingBrush.");
                        }
                    }
                    if (seen.Count != cycle.Length)
                    {
                        throw new InvalidOperationException($"Expected {cycle.Length} ThemeChanged events, got {seen.Count}.");
                    }
                }
                finally
                {
                    host.Close();
                }
            }
            finally
            {
                V2FluxTheme.ThemeChanged -= Handler;
            }
        });
    }

    [Test]
    public async Task Round2TypographyActiveRulesTabAndConnectionsTabsWork()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var app = Avalonia.Application.Current!;
            if (!app.TryFindResource("V2FluxFontNav", app.ActualThemeVariant, out var navObj)
                || navObj is not double navSize
                || !app.TryFindResource("V2FluxFontButton", app.ActualThemeVariant, out var btnObj)
                || btnObj is not double btnSize
                || navSize <= btnSize)
            {
                throw new InvalidOperationException("Expected V2FluxFontNav to be strictly larger than V2FluxFontButton.");
            }

            var rules = new V2FluxRulesView();
            var btnActive = rules.FindControl<Button>("btnSetActiveRules")
                ?? throw new InvalidOperationException("btnSetActiveRules missing in V2FluxRulesView.");
            var panelActive = rules.FindControl<Grid>("panelActiveRules")
                ?? throw new InvalidOperationException("panelActiveRules missing in V2FluxRulesView.");
            if (panelActive.IsVisible)
            {
                throw new InvalidOperationException("panelActiveRules must start hidden.");
            }
            btnActive.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            if (!panelActive.IsVisible)
            {
                throw new InvalidOperationException("Clicking btnSetActiveRules must show panelActiveRules.");
            }

            var conns = new ClashConnectionsView();
            if (conns.FindControl<Button>("btnTabActiveConns") is null
                || conns.FindControl<Button>("btnTabClosedConns") is null
                || conns.FindControl<Button>("btnClearClosedConns") is null)
            {
                throw new InvalidOperationException("ClashConnectionsView must expose Active/Closed switcher and clear button.");
            }
        });
    }

    [Test]
    public async Task ConnectionsDataGridScrollbarSitsBelowRowsAndSegButtonsAreRounded()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var prevLang = v2rayN.Desktop.Common.V2FluxLocalization.CurrentLanguage;
            try
            {
                v2rayN.Desktop.Common.V2FluxLocalization.Apply("ru-RU");
                if (v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_S085") != "Соединения")
                {
                    throw new InvalidOperationException("Expected V2F_S085 in RU to be 'Соединения'.");
                }
                v2rayN.Desktop.Common.V2FluxLocalization.Apply("en");
                if (v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_S085") != "Connections")
                {
                    throw new InvalidOperationException("Expected V2F_S085 in EN to be 'Connections'.");
                }
            }
            finally
            {
                v2rayN.Desktop.Common.V2FluxLocalization.Apply(prevLang);
            }

            var vm = new ServiceLib.ViewModels.ClashConnectionsViewModel();
            for (var i = 0; i < 30; i++)
            {
                vm.ConnectionItems.Add(new ServiceLib.Models.Dto.ClashConnectionModel
                {
                    Id = $"c{i}",
                    Host = $"very-long-hostname-example-{i}.domain.test:443",
                    Rule = "DOMAIN-SUFFIX,domain.test,PROXY",
                    Chains = "→ Xray",
                    Process = "browser.exe"
                });
            }

            var conns = new ClashConnectionsView { DataContext = vm };
            var host = new Window { Content = conns, Width = 800, Height = 360 };
            try
            {
                host.Show();
                host.UpdateLayout();

                var btnActive = conns.FindControl<Button>("btnTabActiveConns")!;
                var btnClosed = conns.FindControl<Button>("btnTabClosedConns")!;
                if (btnActive.CornerRadius != new Avalonia.CornerRadius(8)
                    || btnClosed.CornerRadius != new Avalonia.CornerRadius(8))
                {
                    throw new InvalidOperationException($"Expected rounded CornerRadius(8) on v2f-seg buttons, got active={btnActive.CornerRadius}, closed={btnClosed.CornerRadius}.");
                }

                var grid = conns.FindControl<DataGrid>("lstConnections")!;
                var rows = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(grid)
                    .OfType<Avalonia.Controls.Primitives.DataGridRowsPresenter>()
                    .FirstOrDefault(r => r.Name == "PART_RowsPresenter")
                    ?? throw new InvalidOperationException("PART_RowsPresenter not found in lstConnections.");
                var hScroll = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(grid)
                    .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .FirstOrDefault(s => s.Name == "PART_HorizontalScrollbar")
                    ?? throw new InvalidOperationException("PART_HorizontalScrollbar not found in lstConnections.");

                if (Grid.GetRowSpan(rows) != 1 || Grid.GetColumnSpan(rows) != 2)
                {
                    throw new InvalidOperationException($"PART_RowsPresenter spans must be RowSpan=1, ColumnSpan=2 (got {Grid.GetRowSpan(rows)}, {Grid.GetColumnSpan(rows)}).");
                }
                if (hScroll.IsVisible)
                {
                    var rowsOrigin = Avalonia.VisualExtensions.TranslatePoint(rows, new Avalonia.Point(0, 0), grid)!.Value;
                    var hScrollOrigin = Avalonia.VisualExtensions.TranslatePoint(hScroll, new Avalonia.Point(0, 0), grid)!.Value;
                    var rowsBottom = rowsOrigin.Y + rows.Bounds.Height;
                    if (rowsBottom > hScrollOrigin.Y + 0.5)
                    {
                        throw new InvalidOperationException($"Horizontal scrollbar overlaps rows: rowsBottom={rowsBottom}, hScrollTop={hScrollOrigin.Y}.");
                    }
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task AllDataGridsAcrossViewsHaveNonOverlappingScrollBars()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            static void VerifyHost(string label, Window host)
            {
                host.Show();
                host.UpdateLayout();

                var grids = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(host)
                    .OfType<DataGrid>()
                    .Where(g => g.IsEffectivelyVisible)
                    .ToList();
                if (grids.Count == 0)
                {
                    throw new InvalidOperationException($"{label}: expected at least one visible DataGrid.");
                }

                foreach (var grid in grids)
                {
                    var name = string.IsNullOrEmpty(grid.Name) ? "<unnamed>" : grid.Name;
                    var rows = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(grid)
                        .OfType<Avalonia.Controls.Primitives.DataGridRowsPresenter>()
                        .FirstOrDefault(r => r.Name == "PART_RowsPresenter")
                        ?? throw new InvalidOperationException($"{label}/{name}: PART_RowsPresenter missing.");

                    if (Grid.GetRowSpan(rows) != 1 || Grid.GetColumnSpan(rows) != 2)
                    {
                        throw new InvalidOperationException($"{label}/{name}: PART_RowsPresenter spans must be (1, 2), got ({Grid.GetRowSpan(rows)}, {Grid.GetColumnSpan(rows)}).");
                    }

                    var hScroll = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(grid)
                        .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                        .FirstOrDefault(s => s.Name == "PART_HorizontalScrollbar");
                    var vScroll = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(grid)
                        .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                        .FirstOrDefault(s => s.Name == "PART_VerticalScrollbar");

                    if (hScroll is { AllowAutoHide: true })
                    {
                        throw new InvalidOperationException($"{label}/{name}: PART_HorizontalScrollbar must have AllowAutoHide=false.");
                    }
                    if (vScroll is { AllowAutoHide: true })
                    {
                        throw new InvalidOperationException($"{label}/{name}: PART_VerticalScrollbar must have AllowAutoHide=false.");
                    }
                    if (hScroll is { IsVisible: true })
                    {
                        var rowsOrigin = Avalonia.VisualExtensions.TranslatePoint(rows, new Avalonia.Point(0, 0), grid);
                        var hOrigin = Avalonia.VisualExtensions.TranslatePoint(hScroll, new Avalonia.Point(0, 0), grid);
                        if (rowsOrigin is { } r && hOrigin is { } h && r.Y + rows.Bounds.Height > h.Y + 0.5)
                        {
                            throw new InvalidOperationException($"{label}/{name}: horizontal scrollbar overlaps rows.");
                        }
                    }
                }
            }

            var connsHost = new Window { Content = new ClashConnectionsView(), Width = 900, Height = 500 };
            try { VerifyHost("ClashConnectionsView", connsHost); }
            finally { connsHost.Close(); }

            var rules = new V2FluxRulesView();
            var rulesHost = new Window { Content = rules, Width = 1100, Height = 640 };
            try
            {
                rules.FindControl<Button>("btnEngineV2Flux")!
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                VerifyHost("V2FluxRulesView.Editor", rulesHost);
                rules.FindControl<Button>("btnSetActiveRules")!
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                rules.DisplayActiveRules(new("test", false, false,
                    [new(1, "", "DOMAIN", "example.org", "DIRECT", "", false)], [], []));
                VerifyHost("V2FluxRulesView.ActiveRules", rulesHost);
            }
            finally { rulesHost.Close(); }

            var profileRulesWin = new V2FluxProfileRulesWindow();
            try { VerifyHost("V2FluxProfileRulesWindow", profileRulesWin); }
            finally { profileRulesWin.Close(); }

            var subWin = new V2FluxSubSettingWindow();
            try { VerifyHost("V2FluxSubSettingWindow", subWin); }
            finally { subWin.Close(); }
        });
    }

    [Test]
    public async Task AllMonitoringTabsHaveNonOverlappingScrollBars()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            static void AssertScrollViewerNoOverlap(string label, ScrollViewer sv)
            {
                if (sv.AllowAutoHide)
                {
                    throw new InvalidOperationException($"{label}: ScrollViewer.AllowAutoHide must be false.");
                }
                var presenter = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sv)
                    .OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>()
                    .FirstOrDefault(p => p.Name == "PART_ContentPresenter")
                    ?? throw new InvalidOperationException($"{label}: PART_ContentPresenter missing.");
                var vScroll = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sv)
                    .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .FirstOrDefault(s => s.Name == "PART_VerticalScrollBar");
                if (vScroll is { IsVisible: true })
                {
                    var pOrigin = Avalonia.VisualExtensions.TranslatePoint(presenter, new Avalonia.Point(0, 0), sv);
                    var vOrigin = Avalonia.VisualExtensions.TranslatePoint(vScroll, new Avalonia.Point(0, 0), sv);
                    if (pOrigin is { } p && vOrigin is { } v && p.X + presenter.Bounds.Width > v.X + 0.5)
                    {
                        throw new InvalidOperationException($"{label}: vertical scrollbar overlaps content (contentRight={p.X + presenter.Bounds.Width}, vScrollLeft={v.X}).");
                    }
                }
                var hScroll = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(sv)
                    .OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .FirstOrDefault(s => s.Name == "PART_HorizontalScrollBar");
                if (hScroll is { IsVisible: true })
                {
                    var pOrigin = Avalonia.VisualExtensions.TranslatePoint(presenter, new Avalonia.Point(0, 0), sv);
                    var hOrigin = Avalonia.VisualExtensions.TranslatePoint(hScroll, new Avalonia.Point(0, 0), sv);
                    if (pOrigin is { } p && hOrigin is { } h && p.Y + presenter.Bounds.Height > h.Y + 0.5)
                    {
                        throw new InvalidOperationException($"{label}: horizontal scrollbar overlaps content (contentBottom={p.Y + presenter.Bounds.Height}, hScrollTop={h.Y}).");
                    }
                }
            }

            // Tab 0: MsgView (Log stream / AvaloniaEdit)
            var msgView = new MsgView();
            var editor = msgView.FindControl<AvaloniaEdit.TextEditor>("txtMsg")!;
            editor.Text = string.Join(Environment.NewLine, Enumerable.Range(1, 80).Select(i => $"[INFO] Log line #{i} with enough text to test scrolling layout cleanly."));
            var msgHost = new Window { Content = msgView, Width = 720, Height = 320 };
            try
            {
                msgHost.Show();
                msgHost.UpdateLayout();
                var sv = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(editor)
                    .OfType<ScrollViewer>()
                    .FirstOrDefault()
                    ?? throw new InvalidOperationException("MsgView: ScrollViewer inside txtMsg missing.");
                AssertScrollViewerNoOverlap("MsgView.txtMsg", sv);
            }
            finally
            {
                msgHost.Close();
            }

            // Tab 2: V2FluxClashProxiesView (Proxy groups + details)
            var proxiesVm = new ServiceLib.ViewModels.ClashProxiesViewModel();
            for (var i = 1; i <= 25; i++)
            {
                proxiesVm.ProxyGroups.Add(new ServiceLib.Models.Dto.ClashProxyModel { Name = $"Group-{i}", Type = "Selector", Now = $"Node-{i}" });
                proxiesVm.ProxyDetails.Add(new ServiceLib.Models.Dto.ClashProxyModel { Name = $"Node-{i}", Type = "VLESS", DelayName = "42 ms", Delay = 42 });
            }
            var proxiesView = new V2FluxClashProxiesView { DataContext = proxiesVm };
            var proxiesHost = new Window { Content = proxiesView, Width = 800, Height = 320 };
            try
            {
                proxiesHost.Show();
                proxiesHost.UpdateLayout();
                foreach (var name in new[] { "lstProxyGroups", "lstProxyDetails" })
                {
                    var lb = proxiesView.FindControl<ListBox>(name)!;
                    var sv = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(lb)
                        .OfType<ScrollViewer>()
                        .FirstOrDefault()
                        ?? throw new InvalidOperationException($"V2FluxClashProxiesView.{name}: ScrollViewer missing.");
                    AssertScrollViewerNoOverlap($"V2FluxClashProxiesView.{name}", sv);
                }
            }
            finally
            {
                proxiesHost.Close();
            }

            // Ensure Home lstServerCards still keeps its explicit AllowAutoHide=True opt-in.
            var home = new V2FluxHomeView();
            var lstServers = home.FindControl<ListBox>("lstServerCards")!;
            if (!ScrollViewer.GetAllowAutoHide(lstServers))
            {
                throw new InvalidOperationException("V2FluxHomeView.lstServerCards must retain its explicit ScrollViewer.AllowAutoHide=True opt-in.");
            }
        });
    }

    [Test]
    public async Task HomeOrbTimerPillSitsCloseToOuterOrbitRing()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var home = new V2FluxHomeView();
            var host = new Window { Content = home, Width = 1100, Height = 700 };
            try
            {
                host.Show();
                host.UpdateLayout();

                var ring = home.FindControl<Avalonia.Controls.Shapes.Ellipse>("orbOuterRing")
                    ?? throw new InvalidOperationException("orbOuterRing missing.");
                var orb = home.FindControl<Avalonia.Controls.Primitives.ToggleButton>("btnVpnPower")
                    ?? throw new InvalidOperationException("btnVpnPower missing.");
                var timer = home.FindControl<Border>("pillConnTimer")
                    ?? throw new InvalidOperationException("pillConnTimer missing.");

                var ringOrigin = Avalonia.VisualExtensions.TranslatePoint(ring, new Avalonia.Point(0, 0), home)
                    ?? throw new InvalidOperationException("orbOuterRing origin unavailable.");
                var orbOrigin = Avalonia.VisualExtensions.TranslatePoint(orb, new Avalonia.Point(0, 0), home)
                    ?? throw new InvalidOperationException("btnVpnPower origin unavailable.");
                var timerOrigin = Avalonia.VisualExtensions.TranslatePoint(timer, new Avalonia.Point(0, 0), home)
                    ?? throw new InvalidOperationException("pillConnTimer origin unavailable.");

                var gap = timerOrigin.Y - (orbOrigin.Y + orb.Bounds.Height);
                if (gap is < 8 or > 22)
                {
                    throw new InvalidOperationException($"Expected pillConnTimer gap in [8, 22] px below btnVpnPower, got {gap:F1} px.");
                }

                var ringCenterX = ringOrigin.X + (ring.Bounds.Width / 2.0);
                var orbCenterX = orbOrigin.X + (orb.Bounds.Width / 2.0);
                var timerCenterX = timerOrigin.X + (timer.Bounds.Width / 2.0);
                if (Math.Abs(timerCenterX - ringCenterX) > 1.0 || Math.Abs(timerCenterX - orbCenterX) > 1.0)
                {
                    throw new InvalidOperationException(
                        $"Expected pillConnTimer centered under orbOuterRing/btnVpnPower (timer={timerCenterX:F1}, ring={ringCenterX:F1}, orb={orbCenterX:F1}).");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task RulesTableTypeColumnFitsLongestRuleType()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var rules = new V2FluxRulesView();
            var grid = rules.FindControl<DataGrid>("gridRules")
                ?? throw new InvalidOperationException("gridRules missing.");
            var typeCol = grid.Columns[2];
            if (typeCol.Width.Value < 250 || typeCol.MinWidth < 240)
            {
                throw new InvalidOperationException($"Expected Rules Type column Width >= 250 and MinWidth >= 240, got Width={typeCol.Width.Value}, MinWidth={typeCol.MinWidth}.");
            }
        });
    }

    [Test]
    public async Task CheckPingButtonTogglesSpinnerAnimationWhenBusy()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var home = new V2FluxHomeView();
            var icoIdle = home.FindControl<PathIcon>("icoCheckConn")
                ?? throw new InvalidOperationException("icoCheckConn missing.");
            var icoSpin = home.FindControl<PathIcon>("icoCheckConnSpin")
                ?? throw new InvalidOperationException("icoCheckConnSpin missing.");
            var txtLabel = home.FindControl<TextBlock>("txtCheckConn")
                ?? throw new InvalidOperationException("txtCheckConn missing.");

            home.SetCheckConnBusy(true);
            if (icoIdle.IsVisible || !icoSpin.IsVisible || !icoSpin.Classes.Contains("spinning")
                || txtLabel.Text != v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_CheckingPing"))
            {
                throw new InvalidOperationException("Busy state must hide idle icon, show spinning icon, and switch label to V2F_CheckingPing.");
            }

            home.SetCheckConnBusy(false);
            if (!icoIdle.IsVisible || icoSpin.IsVisible || icoSpin.Classes.Contains("spinning")
                || txtLabel.Text != v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_CheckPing"))
            {
                throw new InvalidOperationException("Idle state must restore idle icon, stop spinning, and switch label back to V2F_CheckPing.");
            }
        });
    }

    [Test]
    public async Task HomeOrbTimerPillHasFixedWidthAndScalesByHourDigits()
    {
        var tiers = new[]
        {
            (Elapsed: TimeSpan.Zero, ExpectedText: "00:00:00", ExpectedWidth: 136.0),
            (Elapsed: TimeSpan.FromHours(11) + TimeSpan.FromMinutes(11) + TimeSpan.FromSeconds(11), ExpectedText: "11:11:11", ExpectedWidth: 136.0),
            (Elapsed: TimeSpan.FromHours(99) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59), ExpectedText: "99:59:59", ExpectedWidth: 136.0),
            (Elapsed: TimeSpan.FromHours(100), ExpectedText: "100:00:00", ExpectedWidth: 148.0),
            (Elapsed: TimeSpan.FromHours(999) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59), ExpectedText: "999:59:59", ExpectedWidth: 148.0),
            (Elapsed: TimeSpan.FromHours(1000), ExpectedText: "1000:00:00", ExpectedWidth: 160.0),
            (Elapsed: TimeSpan.FromHours(10000), ExpectedText: "10000:00:00", ExpectedWidth: 172.0),
        };

        foreach (var (elapsed, expectedText, expectedWidth) in tiers)
        {
            var (text, width) = V2FluxHomeView.FormatConnectionTimer(elapsed);
            if (text != expectedText || Math.Abs(width - expectedWidth) > 0.1)
            {
                throw new InvalidOperationException(
                    $"Expected ({expectedText}, {expectedWidth}) for {elapsed}, got ({text}, {width}).");
            }
        }

        await HeadlessUiSession.RunAsync(() =>
        {
            var home = new V2FluxHomeView();
            var host = new Window { Content = home, Width = 1100, Height = 700 };
            try
            {
                host.Show();
                host.UpdateLayout();

                var pill = home.FindControl<Border>("pillConnTimer")
                    ?? throw new InvalidOperationException("pillConnTimer missing.");
                var txt = home.FindControl<TextBlock>("txtConnTimer")
                    ?? throw new InvalidOperationException("txtConnTimer missing.");

                var fontName = txt.FontFamily.Name ?? string.Empty;
                if (!fontName.Contains("Mono", StringComparison.OrdinalIgnoreCase)
                    && !fontName.Contains("Consolas", StringComparison.OrdinalIgnoreCase)
                    && !fontName.Contains("Menlo", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Expected monospace font family on txtConnTimer, got '{fontName}'.");
                }

                home.ApplyConnectionTimer(TimeSpan.FromSeconds(1));
                host.UpdateLayout();
                var wNarrow = pill.Bounds.Width;
                var hNarrow = pill.Bounds.Height;

                home.ApplyConnectionTimer(TimeSpan.FromHours(88) + TimeSpan.FromMinutes(58) + TimeSpan.FromSeconds(58));
                host.UpdateLayout();
                var wWide = pill.Bounds.Width;
                var hWide = pill.Bounds.Height;

                if (Math.Abs(wNarrow - 136.0) > 0.5 || Math.Abs(wWide - 136.0) > 0.5
                    || Math.Abs(hNarrow - hWide) > 0.5)
                {
                    throw new InvalidOperationException(
                        $"Expected fixed pillConnTimer 136px width and constant height across 2-digit hours, got {wNarrow:F1}x{hNarrow:F1} vs {wWide:F1}x{hWide:F1}.");
                }

                foreach (var hours in new[] { 100, 999 })
                {
                    home.ApplyConnectionTimer(TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(59));
                    host.UpdateLayout();
                    if (Math.Abs(pill.Bounds.Width - 148.0) > 0.5)
                    {
                        throw new InvalidOperationException(
                            $"Expected pillConnTimer width 148px at {hours}h, got {pill.Bounds.Width:F1}.");
                    }

                    var innerAvailable = pill.Bounds.Width - pill.Padding.Left - pill.Padding.Right - pill.BorderThickness.Left - pill.BorderThickness.Right;
                    if (txt.DesiredSize.Width > innerAvailable)
                    {
                        throw new InvalidOperationException(
                            $"txtConnTimer ({txt.Text}, desired={txt.DesiredSize.Width:F1}px) clipped inside pillConnTimer ({innerAvailable:F1}px available).");
                    }
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task RulesImportExportDropdownHasExplicitLabelAndFlyout()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var rules = new V2FluxRulesView();
            var host = new Window { Content = rules, Width = 1120, Height = 680 };
            try
            {
                host.Show();
                host.UpdateLayout();

                var btn = rules.FindControl<Button>("btnMoreRules")
                    ?? throw new InvalidOperationException("btnMoreRules missing.");

                if (!btn.Classes.Contains("v2f-btn-ghost"))
                {
                    throw new InvalidOperationException("btnMoreRules must use v2f-btn-ghost class.");
                }

                var label = btn.Content?.ToString() ?? string.Empty;
                var expected = v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_RulesImportExportMenu");
                if (label == "⋯" || !label.Contains("▾", StringComparison.Ordinal) || label != expected)
                {
                    throw new InvalidOperationException(
                        $"Expected btnMoreRules label '{expected}' with dropdown chevron, got '{label}'.");
                }

                if (btn.Flyout is not MenuFlyout flyout)
                {
                    throw new InvalidOperationException("btnMoreRules must retain a MenuFlyout.");
                }

                var itemNames = flyout.Items.OfType<MenuItem>().Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                if (!itemNames.Contains("btnImportRules") || !itemNames.Contains("btnExportRules"))
                {
                    throw new InvalidOperationException(
                        $"Expected MenuFlyout to contain btnImportRules and btnExportRules, got: {string.Join(", ", itemNames)}.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task HelpViewV2RayNWebsiteButtonPointsToUpstreamAndNoDuplicateGithubButton()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var help = new V2FluxHelpView();
            if (help.FindControl<Button>("btnGithubUpstream") is not null)
            {
                throw new InvalidOperationException("btnGithubUpstream must be removed from V2FluxHelpView.");
            }

            var wrap = help.FindControl<WrapPanel>("coreLinksWrap")
                ?? throw new InvalidOperationException("coreLinksWrap missing in V2FluxHelpView.");

            var v2rayNBtn = wrap.Children
                .OfType<Button>()
                .FirstOrDefault(b => b.Content?.ToString()?.Contains("v2rayN", StringComparison.OrdinalIgnoreCase) == true)
                ?? throw new InvalidOperationException("v2rayN website button missing in coreLinksWrap.");

            var targetUrl = v2rayNBtn.Tag as string;
            if (targetUrl != ServiceLib.V2Flux.V2FluxConstants.UpstreamRepositoryUrl)
            {
                throw new InvalidOperationException(
                    $"Expected v2rayN website button URL '{ServiceLib.V2Flux.V2FluxConstants.UpstreamRepositoryUrl}', got '{targetUrl}'.");
            }
        });
    }

    [Test]
    public async Task ActiveRulesCollapsesMandatoryGuardRulesByDefaultAndExpandsOnToggle()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var rules = new V2FluxRulesView();
            var grid = rules.FindControl<DataGrid>("gridActiveRules")
                ?? throw new InvalidOperationException("gridActiveRules missing.");

            var snapshot = new ServiceLib.V2Flux.ActiveProfileRulesSnapshot(
                "TestProfile",
                FromRunningPlan: true,
                Incomplete: false,
                Rules:
                [
                    new(1, "v2Flux system rules", "GEOIP", "private", "DIRECT", "no-resolve", false),
                    new(2, "v2Flux mandatory guard rules", "DOMAIN-SUFFIX", "mc.yandex.ru", "REJECT", string.Empty, false),
                    new(3, "v2Flux mandatory guard rules", "GEOSITE", "yandex", "DIRECT", string.Empty, false),
                    new(4, "v2Flux user rules", "DOMAIN-SUFFIX", "example.com", "PROXY", string.Empty, false),
                ],
                Skipped: [],
                Warnings: []);

            rules.DisplayActiveRules(snapshot);
            var collapsed = (grid.ItemsSource as IEnumerable<ProfileRuleRow>)?.ToList()
                ?? throw new InvalidOperationException("gridActiveRules.ItemsSource missing.");
            if (collapsed.Count != 3 || !collapsed.Any(r => r.IsGuardGroupHeader && r.OrderText == "▸"))
            {
                throw new InvalidOperationException(
                    $"Expected 3 rows (system + collapsed guard header + user), got {collapsed.Count}.");
            }

            rules.ToggleGuardRulesGroup();
            var expanded = (grid.ItemsSource as IEnumerable<ProfileRuleRow>)?.ToList()
                ?? throw new InvalidOperationException("gridActiveRules.ItemsSource missing after toggle.");
            if (expanded.Count != 5 || !expanded.Any(r => r.IsGuardGroupHeader && r.OrderText == "▾")
                || !expanded.Any(r => r.Value == "mc.yandex.ru"))
            {
                throw new InvalidOperationException(
                    $"Expected 5 rows after expanding guard group, got {expanded.Count}.");
            }

            rules.ToggleGuardRulesGroup();
            var collapsedAgain = (grid.ItemsSource as IEnumerable<ProfileRuleRow>)?.ToList()
                ?? throw new InvalidOperationException("gridActiveRules.ItemsSource missing after collapse.");
            if (collapsedAgain.Count != 3)
            {
                throw new InvalidOperationException(
                    $"Expected 3 rows after collapsing guard group, got {collapsedAgain.Count}.");
            }
        });
    }
}
