using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class HeadlessUiLayoutTests
{
    private static readonly string[] RequiredBrushKeys =
    [
        "V2FluxBgBrush",
        "V2FluxPanelBrush",
        "V2FluxPanel2Brush",
        "V2FluxPanel3Brush",
        "V2FluxInputBgBrush",
        "V2FluxBorderBrush",
        "V2FluxBorderStrongBrush",
        "V2FluxTextBrush",
        "V2FluxTextStrongBrush",
        "V2FluxMutedBrush",
        "V2FluxDimBrush",
        "V2FluxAccentBrush",
        "V2FluxAccentSoftBrush",
        "V2FluxAccentBorderBrush",
        "V2FluxSuccessBrush",
        "V2FluxWarningBrush",
        "V2FluxDangerBrush",
        "V2FluxDangerBgBrush",
        "V2FluxNavBgBrush",
        "V2FluxHeroBgBrush",
        "V2FluxOrbBgBrush",
        "V2FluxOrbOnBgBrush"
    ];

    [Test]
    public async Task AllSixV2FluxThemesResolveEveryRequiredBrushToken()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var app = Application.Current!;
            var missing = new List<string>();

            foreach (var themeName in V2FluxTheme.CustomThemeNames)
            {
                V2FluxTheme.Apply(themeName);
                var variant = app.RequestedThemeVariant;

                foreach (var key in RequiredBrushKeys)
                {
                    if (!app.TryFindResource(key, variant, out var value) || value is not IBrush)
                    {
                        missing.Add($"{themeName}:{key}");
                    }
                }
            }

            if (missing.Count > 0)
            {
                throw new InvalidOperationException("Missing brush tokens: " + string.Join(", ", missing));
            }
        });
    }

    [Test]
    public async Task MainWindowTopBarFitsAt1280WithoutHorizontalScroll()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var window = new MainWindow
            {
                Width = 1280,
                Height = 800
            };
            try
            {
                window.Show();
                window.UpdateLayout();

                var titleBar = window.FindControl<Border>("titleBarHost")
                    ?? throw new InvalidOperationException("titleBarHost not found.");
                var scrollViewer = titleBar.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
                    ?? throw new InvalidOperationException("Top-bar ScrollViewer not found.");

                if (scrollViewer.Viewport.Width <= 0)
                {
                    throw new InvalidOperationException($"Top-bar viewport width is invalid: {scrollViewer.Viewport.Width}");
                }

                if (scrollViewer.Extent.Width > scrollViewer.Viewport.Width + 1.0)
                {
                    throw new InvalidOperationException(
                        $"Top-bar overflows at 1280px: Extent.Width={scrollViewer.Extent.Width:0.#} > Viewport.Width={scrollViewer.Viewport.Width:0.#}");
                }

                string[] requiredButtons =
                [
                    "btnNavHome", "btnNavRules", "btnNavMonitoring",
                    "btnNavSettings", "btnNavHelp", "btnNavUpdates",
                    "btnV2FluxMenu", "btnThemeMenu", "btnReload"
                ];
                foreach (var name in requiredButtons)
                {
                    var btn = window.FindControl<Button>(name)
                        ?? throw new InvalidOperationException($"Button '{name}' not found.");
                    if (!btn.IsVisible || btn.Bounds.Width <= 0)
                    {
                        throw new InvalidOperationException($"Button '{name}' is hidden or collapsed (visible={btn.IsVisible}, width={btn.Bounds.Width:0.#}).");
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    public async Task KeyV2FluxViewsAndWindowsInstantiateAndLayoutCleanly()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var views = new (string Name, Control View)[]
            {
                ("V2FluxHomeView", new V2FluxHomeView()),
                ("V2FluxRulesView", new V2FluxRulesView()),
                ("V2FluxMonitoringView", new V2FluxMonitoringView()),
                ("V2FluxHelpView", new V2FluxHelpView()),
                ("V2FluxQrcodeView", new V2FluxQrcodeView("vless://test@example.com:443#Test")),
            };

            foreach (var (name, view) in views)
            {
                var host = new Window { Width = 1280, Height = 800, Content = view };
                try
                {
                    host.Show();
                    host.UpdateLayout();
                    if (view.Bounds.Width <= 0 || view.Bounds.Height <= 0)
                    {
                        throw new InvalidOperationException($"{name} collapsed: {view.Bounds.Width}x{view.Bounds.Height}");
                    }
                }
                finally
                {
                    host.Close();
                }
            }

            // V2FluxSettingsView: cycle through all 10 categories.
            var settingsView = new V2FluxSettingsView();
            var settingsHost = new Window { Width = 1280, Height = 800, Content = settingsView };
            try
            {
                settingsHost.Show();
                for (var i = 0; i < 10; i++)
                {
                    settingsView.SelectCategory(i);
                    settingsHost.UpdateLayout();
                }
                if (settingsView.Bounds.Width <= 0 || settingsView.Bounds.Height <= 0)
                {
                    throw new InvalidOperationException($"V2FluxSettingsView collapsed: {settingsView.Bounds.Width}x{settingsView.Bounds.Height}");
                }
            }
            finally
            {
                settingsHost.Close();
            }

            // Standalone modal/popup windows (parameterless constructors).
            var windows = new Window[]
            {
                new V2FluxSubEditWindow(),
                new V2FluxServerActionsWindow(),
                new V2FluxServerListActionsWindow(),
                new V2FluxTrayPopupWindow()
            };

            foreach (var win in windows)
            {
                try
                {
                    win.Show();
                    win.UpdateLayout();
                    if (win.Bounds.Width <= 0 || win.Bounds.Height <= 0)
                    {
                        throw new InvalidOperationException($"{win.GetType().Name} collapsed: {win.Bounds.Width}x{win.Bounds.Height}");
                    }
                }
                finally
                {
                    win.Close();
                }
            }
        });
    }

    [Test]
    public async Task V2FluxSettingsViewTracksCoreDirtyStateAndDiscardsCleanly()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var settings = new V2FluxSettingsView();
            var host = new Window { Width = 1280, Height = 800, Content = settings };
            try
            {
                host.Show();
                host.UpdateLayout();

                var toggle = settings.FindControl<ToggleSwitch>("togGlobalIncludeReject")
                    ?? throw new InvalidOperationException("togGlobalIncludeReject not found.");
                var saveBtn = settings.FindControl<Button>("btnSaveSettings")
                    ?? throw new InvalidOperationException("btnSaveSettings not found.");
                var discardBtn = settings.FindControl<Button>("btnDiscardCoreChanges")
                    ?? throw new InvalidOperationException("btnDiscardCoreChanges not found.");

                if (settings.HasPendingCoreChanges || saveBtn.IsEnabled || discardBtn.IsVisible)
                {
                    throw new InvalidOperationException("Settings view should start clean.");
                }

                var original = toggle.IsChecked;
                toggle.IsChecked = !(original == true);
                host.UpdateLayout();

                if (!settings.HasPendingCoreChanges || !saveBtn.IsEnabled || !discardBtn.IsVisible || !saveBtn.Classes.Contains("v2f-btn-accent"))
                {
                    throw new InvalidOperationException("Settings view did not enter highlighted dirty state.");
                }

                discardBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                host.UpdateLayout();

                if (settings.HasPendingCoreChanges || saveBtn.IsEnabled || discardBtn.IsVisible || toggle.IsChecked != original)
                {
                    throw new InvalidOperationException("Discard did not cleanly restore core settings state.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task V2FluxHomeViewAdaptsCleanlyAcrossWideCompactAndNarrowWidths()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var view = new V2FluxHomeView();
            var host = new Window { Width = 1280, Height = 800, Content = view };
            try
            {
                host.Show();
                var cases = new[] { (1280, 800, "Wide"), (1024, 700, "Compact"), (880, 640, "Narrow") };
                foreach (var (w, h, label) in cases)
                {
                    host.Width = w;
                    host.Height = h;
                    view.ApplyResponsiveLayout(w);
                    host.UpdateLayout();

                    var colServers = view.FindControl<Control>("colServers")
                        ?? throw new InvalidOperationException("colServers not found.");
                    var colHero = view.FindControl<Control>("colHero")
                        ?? throw new InvalidOperationException("colHero not found.");
                    var colRight = view.FindControl<Control>("colRight")
                        ?? throw new InvalidOperationException("colRight not found.");

                    if (colHero.Bounds.Width < 340)
                    {
                        throw new InvalidOperationException($"{label} ({w}x{h}): colHero too narrow ({colHero.Bounds.Width:0.#}px < 340px).");
                    }
                    if (colServers.Bounds.Width < 240)
                    {
                        throw new InvalidOperationException($"{label} ({w}x{h}): colServers too narrow ({colServers.Bounds.Width:0.#}px < 240px).");
                    }
                    if (colRight.Bounds.Width <= 0 || colRight.Bounds.Height <= 0)
                    {
                        throw new InvalidOperationException($"{label} ({w}x{h}): colRight collapsed ({colRight.Bounds.Width:0.#}x{colRight.Bounds.Height:0.#}).");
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
    public async Task MainWindowAndHomeViewRenderAcrossAllSixThemes()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var window = new MainWindow { Width = 1280, Height = 800 };
            try
            {
                window.Show();
                foreach (var themeName in V2FluxTheme.CustomThemeNames)
                {
                    V2FluxTheme.Apply(themeName);
                    window.UpdateLayout();
                    if (window.Bounds.Width <= 0 || window.Bounds.Height <= 0)
                    {
                        throw new InvalidOperationException($"MainWindow collapsed under theme '{themeName}'.");
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Test]
    public async Task HomeTrafficChartRendersPointsWithinCanvasBounds()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ServiceLib.Handler.Data.ConfigTextHandler.Config;
            var origSpeed = config.GuiItem.DisplayRealTimeSpeed;
            var origHide = config.V2FluxItem.HideHomeTraffic;
            config.GuiItem.DisplayRealTimeSpeed = true;
            config.V2FluxItem.HideHomeTraffic = false;
            var view = new V2FluxHomeView();
            var host = new Window { Width = 1280, Height = 800, Content = view };
            try
            {
                host.Show();
                host.UpdateLayout();

                long[] downs = [1024, 51200, 128000, 64000, 256000];
                long[] ups = [512, 8192, 32000, 16000, 48000];
                for (var i = 0; i < downs.Length; i++)
                {
                    view.AddTrafficSample(downs[i], ups[i]);
                }
                host.UpdateLayout();

                var canvas = view.FindControl<Canvas>("canvasTrafficChart")
                    ?? throw new InvalidOperationException("canvasTrafficChart not found.");
                var polyDown = view.FindControl<Avalonia.Controls.Shapes.Polyline>("polyTrafficDown")
                    ?? throw new InvalidOperationException("polyTrafficDown not found.");
                var polyUp = view.FindControl<Avalonia.Controls.Shapes.Polyline>("polyTrafficUp")
                    ?? throw new InvalidOperationException("polyTrafficUp not found.");

                if (polyDown.Points.Count != downs.Length || polyUp.Points.Count != ups.Length)
                {
                    throw new InvalidOperationException($"Expected {downs.Length} points, got down={polyDown.Points.Count}, up={polyUp.Points.Count}.");
                }

                var maxX = canvas.Bounds.Width + 1.0;
                var maxY = canvas.Bounds.Height + 1.0;
                foreach (var pt in polyDown.Points.Concat(polyUp.Points))
                {
                    if (pt.X < -0.5 || pt.X > maxX || pt.Y < -0.5 || pt.Y > maxY)
                    {
                        throw new InvalidOperationException($"Traffic point out of canvas bounds: ({pt.X:0.#},{pt.Y:0.#}) vs ({canvas.Bounds.Width:0.#}x{canvas.Bounds.Height:0.#}).");
                    }
                }
            }
            finally
            {
                host.Close();
                config.GuiItem.DisplayRealTimeSpeed = origSpeed;
                config.V2FluxItem.HideHomeTraffic = origHide;
            }
        });
    }

    [Test]
    public async Task LiveLanguageSwitchUpdatesMainWindowAndHomeViewImmediately()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            V2FluxLocalization.Apply("ru");
            var window = new MainWindow { Width = 1280, Height = 800 };
            try
            {
                window.Show();
                window.UpdateLayout();

                string GetNavText(string buttonName)
                {
                    var btn = window.FindControl<Button>(buttonName)
                        ?? throw new InvalidOperationException($"Button '{buttonName}' not found.");
                    var tb = btn.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()
                        ?? throw new InvalidOperationException($"TextBlock inside '{buttonName}' not found.");
                    return tb.Text ?? string.Empty;
                }

                if (GetNavText("btnNavHome") != "Главная" || GetNavText("btnNavSettings") != "Настройки")
                {
                    throw new InvalidOperationException($"Expected RU nav labels, got '{GetNavText("btnNavHome")}' / '{GetNavText("btnNavSettings")}'.");
                }

                V2FluxLocalization.Apply("en");
                window.UpdateLayout();

                if (GetNavText("btnNavHome") != "Home" || GetNavText("btnNavSettings") != "Settings")
                {
                    throw new InvalidOperationException($"Expected EN nav labels, got '{GetNavText("btnNavHome")}' / '{GetNavText("btnNavSettings")}'.");
                }

                var titleBar = window.FindControl<Border>("titleBarHost")!;
                var scrollViewer = titleBar.GetVisualDescendants().OfType<ScrollViewer>().First();
                if (scrollViewer.Extent.Width > scrollViewer.Viewport.Width + 1.0)
                {
                    throw new InvalidOperationException(
                        $"EN top-bar overflows at 1280px: Extent={scrollViewer.Extent.Width:0.#} > Viewport={scrollViewer.Viewport.Width:0.#}");
                }
            }
            finally
            {
                V2FluxLocalization.Apply("ru");
                window.Close();
            }
        });
    }
}
