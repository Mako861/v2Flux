using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ServiceLib.Handler.Data;
using v2rayN.Desktop.Views;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class MinimalModeTests
{
    [Test]
    public async Task ComputeCenteredPositionCentersAndClampsToWorkingArea()
    {
        var area = new PixelRect(0, 0, 1920, 1040);

        // Shrink 1280x800 centered on 1920x1040 -> 460x580 preserves exact center.
        var shrunk = MainWindow.ComputeCenteredPosition(new PixelPoint(320, 120), 1280, 800, 460, 580, area);
        await Assert.That(shrunk).IsEqualTo(new PixelPoint(730, 230));

        // Expand back from exact center -> restores exact original top-left.
        var expanded = MainWindow.ComputeCenteredPosition(shrunk, 460, 580, 1280, 800, area);
        await Assert.That(expanded).IsEqualTo(new PixelPoint(320, 120));

        // Expand when mini-window is near right/bottom edge -> clamped inside working area.
        var nearBottomRight = MainWindow.ComputeCenteredPosition(new PixelPoint(1440, 440), 460, 580, 1280, 800, area);
        await Assert.That(nearBottomRight).IsEqualTo(new PixelPoint(640, 240));

        // Expand when mini-window is near left/top edge -> clamped inside working area.
        var nearTopLeft = MainWindow.ComputeCenteredPosition(new PixelPoint(10, 10), 460, 580, 1280, 800, area);
        await Assert.That(nearTopLeft).IsEqualTo(new PixelPoint(0, 0));

        // Multi-monitor negative X working area clamps cleanly inside that monitor.
        var leftMonitor = new PixelRect(-1920, 0, 1920, 1040);
        var onLeftMonitor = MainWindow.ComputeCenteredPosition(new PixelPoint(-1900, 100), 460, 580, 1280, 800, leftMonitor);
        await Assert.That(onLeftMonitor).IsEqualTo(new PixelPoint(-1920, 0));

        // Window larger than working area pins safely to (area.X, area.Y).
        var tinyArea = new PixelRect(100, 50, 800, 600);
        var oversized = MainWindow.ComputeCenteredPosition(new PixelPoint(200, 100), 460, 580, 1280, 800, tinyArea);
        await Assert.That(oversized).IsEqualTo(new PixelPoint(100, 50));
    }

    [Test]
    public async Task ComputeDissolveAlphaRampsMonotonically()
    {
        // Dissolve alpha ramps monotonically and symmetrically (EaseInOutSine) for fade-out and fade-in.
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.0, fadeIn: false)).IsEqualTo((byte)255);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(1.0, fadeIn: false)).IsEqualTo((byte)0);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: false)).IsGreaterThan((byte)0);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: false)).IsLessThan((byte)255);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.0, fadeIn: true)).IsEqualTo((byte)0);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(1.0, fadeIn: true)).IsEqualTo((byte)255);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: true)).IsGreaterThanOrEqualTo((byte)127);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: true)).IsLessThanOrEqualTo((byte)128);
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.25, fadeIn: true)).IsLessThan(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: true));
        await Assert.That(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.5, fadeIn: true)).IsLessThan(V2FluxWindowTransitionController.ComputeDissolveAlpha(0.75, fadeIn: true));
    }

    [Test]
    public async Task MinimalModeToggleShrinksAndRestoresHomeAndMainWindowCleanly()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ConfigTextHandler.Config;
            config.V2FluxItem ??= new();
            var prevMinimal = config.V2FluxItem.MinimalHomeMode;
            config.V2FluxItem.MinimalHomeMode = false;

            var window = new MainWindow { Width = 1280, Height = 800 };
            var home = new V2FluxHomeView();
            Geometry? compressData = null;
            Geometry? expandData = null;
            try
            {
                window.Show();
                window.UpdateLayout();

                home.MinimalModeChanged += window.ApplyMinimalWindowMode;

                var navTabsScroll = window.FindControl<Control>("navTabsScroll")!;
                var btnV2FluxMenu = window.FindControl<Control>("btnV2FluxMenu")!;
                var btnThemeMenu = window.FindControl<Control>("btnThemeMenu")!;
                var btnReload = window.FindControl<Control>("btnReload")!;
                var btnWinMaximize = window.FindControl<Control>("btnWinMaximize")!;
                var colServers = home.FindControl<Control>("colServers")!;
                var colRight = home.FindControl<Control>("colRight")!;
                var cardProtection = home.FindControl<Control>("cardProtection")!;
                var icoMinimalMode = home.FindControl<PathIcon>("icoMinimalMode")!;

                // Initial full state.
                compressData = icoMinimalMode.Data;
                if (!navTabsScroll.IsVisible || !colServers.IsVisible || !colRight.IsVisible || !cardProtection.IsVisible)
                {
                    throw new InvalidOperationException("Full mode controls must be visible initially.");
                }

                // Enter minimal mode.
                config.V2FluxItem.MinimalHomeMode = true;
                home.ApplyMinimalMode();
                expandData = icoMinimalMode.Data;
                if (window.Width != 460 || window.Height != 580 || window.MinWidth != 420 || window.MinHeight != 520)
                {
                    throw new InvalidOperationException($"Unexpected minimal window dimensions: {window.Width}x{window.Height} (min {window.MinWidth}x{window.MinHeight}).");
                }
                if (navTabsScroll.IsVisible || btnV2FluxMenu.IsVisible || btnThemeMenu.IsVisible || btnReload.IsVisible || btnWinMaximize.IsVisible)
                {
                    throw new InvalidOperationException("Top-bar full controls must be hidden in minimal mode.");
                }
                if (colServers.IsVisible || colRight.IsVisible || cardProtection.IsVisible)
                {
                    throw new InvalidOperationException("Home side columns and protection card must be hidden in minimal mode.");
                }
                if (ReferenceEquals(compressData, expandData) || expandData is null)
                {
                    throw new InvalidOperationException("btnMinimalMode icon must switch between compress and expand arrows.");
                }

                // Resize while in minimal mode must not restore hidden columns.
                home.ApplyResponsiveLayout(1280);
                if (colServers.IsVisible || colRight.IsVisible || cardProtection.IsVisible)
                {
                    throw new InvalidOperationException("Responsive layout must keep side columns hidden in minimal mode.");
                }

                // Exit minimal mode -> restores full window and Home layout cleanly.
                config.V2FluxItem.MinimalHomeMode = false;
                home.ApplyMinimalMode();
                if (window.Width != 1280 || window.Height != 800 || window.MinWidth != 860 || window.MinHeight != 600)
                {
                    throw new InvalidOperationException($"Unexpected restored window dimensions: {window.Width}x{window.Height} (min {window.MinWidth}x{window.MinHeight}).");
                }
                if (!navTabsScroll.IsVisible || !btnV2FluxMenu.IsVisible || !btnThemeMenu.IsVisible || !btnReload.IsVisible || !btnWinMaximize.IsVisible)
                {
                    throw new InvalidOperationException("Top-bar full controls must reappear after exiting minimal mode.");
                }
                if (!colServers.IsVisible || !colRight.IsVisible || !cardProtection.IsVisible)
                {
                    throw new InvalidOperationException("Home side columns and protection card must reappear after exiting minimal mode.");
                }
                if (!ReferenceEquals(icoMinimalMode.Data, compressData))
                {
                    throw new InvalidOperationException("btnMinimalMode icon must return to compress arrow after exiting minimal mode.");
                }
            }
            finally
            {
                config.V2FluxItem.MinimalHomeMode = prevMinimal;
                window.Close();
            }
        });
    }

    [Test]
    public async Task RepeatedMinimalTogglePreservesExactSizeAndPosition()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ConfigTextHandler.Config;
            config.V2FluxItem ??= new();
            var prevMinimal = config.V2FluxItem.MinimalHomeMode;
            config.V2FluxItem.MinimalHomeMode = false;

            var initialPos = new PixelPoint(240, 110);
            var window = new MainWindow { Width = 1280, Height = 800, Position = initialPos };
            var home = new V2FluxHomeView();
            try
            {
                window.Show();
                window.Position = initialPos;
                window.UpdateLayout();
                home.MinimalModeChanged += window.ApplyMinimalWindowMode;

                for (var i = 0; i < 5; i++)
                {
                    config.V2FluxItem.MinimalHomeMode = true;
                    home.ApplyMinimalMode();
                    if (window.Width != 460 || window.Height != 580)
                    {
                        throw new InvalidOperationException($"Iteration {i + 1}: unexpected minimal size {window.Width}x{window.Height}.");
                    }

                    config.V2FluxItem.MinimalHomeMode = false;
                    home.ApplyMinimalMode();
                    if (window.Width != 1280 || window.Height != 800 || window.Position != initialPos)
                    {
                        throw new InvalidOperationException(
                            $"Iteration {i + 1}: drift detected ({window.Width}x{window.Height} @ {window.Position}, expected 1280x800 @ {initialPos}).");
                    }
                }
            }
            finally
            {
                config.V2FluxItem.MinimalHomeMode = prevMinimal;
                window.Close();
            }
        });
    }
}
