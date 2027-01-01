using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

public class TrayPopupTests
{
    [Test]
    public async Task ComputePopupPositionAnchorsToAllFourTaskbarEdges()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);
        const int w = 340;
        const int h = 460;
        const int m = 10;

        // Bottom taskbar (40 px) -> bottom-right
        var bottomWork = new PixelRect(0, 0, 1920, 1040);
        var pBottom = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, bottomWork, w, h, m, anchorPos: null, isMacOs: false);
        await Assert.That(pBottom).IsEqualTo(new PixelPoint(1920 - w - m, 1040 - h - m));

        // Top taskbar (40 px) -> top-right
        var topWork = new PixelRect(0, 40, 1920, 1040);
        var pTop = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, topWork, w, h, m, anchorPos: null, isMacOs: false);
        await Assert.That(pTop).IsEqualTo(new PixelPoint(1920 - w - m, 40 + m));

        // Left taskbar (60 px) -> bottom-left
        var leftWork = new PixelRect(60, 0, 1860, 1080);
        var pLeft = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, leftWork, w, h, m, anchorPos: null, isMacOs: false);
        await Assert.That(pLeft).IsEqualTo(new PixelPoint(60 + m, 1080 - h - m));

        // Right taskbar (60 px) -> bottom-right
        var rightWork = new PixelRect(0, 0, 1860, 1080);
        var pRight = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, rightWork, w, h, m, anchorPos: null, isMacOs: false);
        await Assert.That(pRight).IsEqualTo(new PixelPoint(1860 - w - m, 1080 - h - m));

        // Auto-hidden taskbar -> bottom-right
        var pAuto = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, bounds, w, h, m, anchorPos: null, isMacOs: false);
        await Assert.That(pAuto).IsEqualTo(new PixelPoint(1920 - w - m, 1080 - h - m));
    }

    [Test]
    public async Task ComputePopupPositionAnchorsToTopMenuBarOnMacOs()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);
        var work = new PixelRect(0, 25, 1920, 985);
        const int w = 340;
        const int h = 460;
        const int m = 10;

        var pMac = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, work, w, h, m, anchorPos: null, isMacOs: true);
        await Assert.That(pMac).IsEqualTo(new PixelPoint(1920 - w - m, 25 + m));
    }

    [Test]
    public async Task SecondClickDebounceSuppressesImmediateReopenAfterDeactivate()
    {
        var t0 = DateTimeOffset.UtcNow;
        var threshold = TimeSpan.FromMilliseconds(350);

        await Assert.That(V2FluxTrayPopupWindow.ShouldSuppressReopen(false, t0, t0 + TimeSpan.FromMilliseconds(120), threshold)).IsTrue();
        await Assert.That(V2FluxTrayPopupWindow.ShouldSuppressReopen(false, t0, t0 + TimeSpan.FromMilliseconds(600), threshold)).IsFalse();
        await Assert.That(V2FluxTrayPopupWindow.ShouldSuppressReopen(true, t0, t0 + TimeSpan.FromMilliseconds(50), threshold)).IsFalse();
        await Assert.That(V2FluxTrayPopupWindow.ShouldSuppressReopen(false, DateTimeOffset.MinValue, t0, threshold)).IsFalse();
    }

    [Test]
    public async Task ComputeServerPageRangeHandlesEmptySingleAndMultiPageLists()
    {
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(0, 50, 0, -1, true))
            .IsEqualTo((0, 0, 0, 0));
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(50, 50, 0, 49, true))
            .IsEqualTo((0, 1, 0, 50));
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(51, 50, 0, 50, true))
            .IsEqualTo((1, 2, 50, 1));
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(123, 50, 0, 105, true))
            .IsEqualTo((2, 3, 100, 23));
        // Manual page selection overrides active index.
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(123, 50, 1, 105, false))
            .IsEqualTo((1, 3, 50, 50));
        // Out-of-range page requests clamp cleanly.
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(123, 50, 99, 0, false))
            .IsEqualTo((2, 3, 100, 23));
        await Assert.That(V2FluxTrayPopupWindow.ComputeServerPageRange(123, 50, -5, 0, false))
            .IsEqualTo((0, 3, 0, 50));
    }

    [Test]
    public async Task ComboBoxPopupResourcesFollowActiveV2FluxTheme()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var app = Application.Current!;
            v2rayN.Desktop.Common.V2FluxTheme.Apply(nameof(ServiceLib.Enums.ETheme.V2Flux));
            if (!app.TryFindResource("ComboBoxPopupBackground", app.ActualThemeVariant, out var darkBg)
                || darkBg is not Avalonia.Media.ISolidColorBrush darkBrush
                || darkBrush.Color != Avalonia.Media.Color.Parse("#120F21"))
            {
                throw new InvalidOperationException("Dark V2Flux theme did not override ComboBoxPopupBackground.");
            }

            v2rayN.Desktop.Common.V2FluxTheme.Apply(nameof(ServiceLib.Enums.ETheme.V2FluxLight));
            if (!app.TryFindResource("ComboBoxPopupBackground", app.ActualThemeVariant, out var lightBg)
                || lightBg is not Avalonia.Media.ISolidColorBrush lightBrush
                || lightBrush.Color != Avalonia.Media.Color.Parse("#E7E0D5"))
            {
                throw new InvalidOperationException("Light V2Flux theme did not override ComboBoxPopupBackground.");
            }

            v2rayN.Desktop.Common.V2FluxTheme.Apply(nameof(ServiceLib.Enums.ETheme.V2Flux));
        });
    }

    [Test]
    public async Task RightClickAvaloniaTrayPopupRootIsInterceptedClosedAndTriggersV2FluxPopup()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            V2FluxTrayMenuBuilder.EnsureWindowInterceptHook();
            var triggered = 0;
            using var _ = V2FluxTrayMenuBuilder.SetInterceptOverrideForTest(() => triggered++);

            var regular = new Window { Name = "RegularTestWindow", Width = 200, Height = 120 };
            try
            {
                regular.Show();
                Dispatcher.UIThread.RunJobs();
                if (!regular.IsVisible || triggered != 0)
                {
                    throw new InvalidOperationException("Regular windows must not be intercepted by V2FluxTrayMenuBuilder.");
                }
            }
            finally
            {
                regular.Close();
            }

            var fakeTrayRoot = new Window { Name = "AvaloniaTrayPopupRoot_v2Flux", Width = 20, Height = 20 };
            try
            {
                fakeTrayRoot.Show();
                Dispatcher.UIThread.RunJobs();
                if (fakeTrayRoot.IsVisible)
                {
                    throw new InvalidOperationException("AvaloniaTrayPopupRoot window must be hidden and closed immediately.");
                }
                if (triggered != 1)
                {
                    throw new InvalidOperationException($"Expected tray intercept callback once, got {triggered}.");
                }
            }
            finally
            {
                try
                {
                    fakeTrayRoot.Close();
                }
                catch
                {
                    // Already closed by interceptor.
                }
            }
        });
    }
}
