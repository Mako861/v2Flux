using Avalonia;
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
}
