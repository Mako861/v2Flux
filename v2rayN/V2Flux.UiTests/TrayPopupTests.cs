using Avalonia;
using Avalonia.Controls;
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
        var pBottom = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, bottomWork, w, h, m);
        await Assert.That(pBottom).IsEqualTo(new PixelPoint(1920 - w - m, 1040 - h - m));

        // Top taskbar (40 px) -> top-right
        var topWork = new PixelRect(0, 40, 1920, 1040);
        var pTop = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, topWork, w, h, m);
        await Assert.That(pTop).IsEqualTo(new PixelPoint(1920 - w - m, 40 + m));

        // Left taskbar (60 px) -> bottom-left
        var leftWork = new PixelRect(60, 0, 1860, 1080);
        var pLeft = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, leftWork, w, h, m);
        await Assert.That(pLeft).IsEqualTo(new PixelPoint(60 + m, 1080 - h - m));

        // Right taskbar (60 px) -> bottom-right
        var rightWork = new PixelRect(0, 0, 1860, 1080);
        var pRight = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, rightWork, w, h, m);
        await Assert.That(pRight).IsEqualTo(new PixelPoint(1860 - w - m, 1080 - h - m));

        // Auto-hidden taskbar -> bottom-right
        var pAuto = V2FluxTrayPopupWindow.ComputePopupPosition(bounds, bounds, w, h, m);
        await Assert.That(pAuto).IsEqualTo(new PixelPoint(1920 - w - m, 1080 - h - m));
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
}
