using Avalonia;
using V2Flux.Core;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

public class Wave2MacOsUiTests
{
    [Test]
    public async Task TrayPopupAnchorsToTopMenuBarOnMacOsEvenWhenBottomDockInsetIsLarger()
    {
        var bounds = new PixelRect(0, 0, 1440, 900);
        // Top menu bar = 24 px, bottom Dock = 80 px.
        var workingArea = new PixelRect(0, 24, 1440, 796);
        var pos = V2FluxTrayPopupWindow.ComputePopupPosition(
            bounds,
            workingArea,
            popupWidth: 320,
            popupHeight: 400,
            margin: 4,
            anchorPos: null,
            isMacOs: true);

        await Assert.That(pos.Y).IsEqualTo(workingArea.Y + 4);
        await Assert.That(pos.X).IsEqualTo(workingArea.Right - 320 - 4);
    }

    [Test]
    public async Task ProcessRuleActionsDetectsMacOsSystemPathsAndUsesAppBundleRoot()
    {
        await Assert.That(V2FluxProcessRuleActions.IsSystemProcessPath("/System/Library/CoreServices/Finder.app/Contents/MacOS/Finder")).IsTrue();
        await Assert.That(V2FluxProcessRuleActions.IsSystemProcessPath("/usr/libexec/airportd")).IsTrue();
        await Assert.That(V2FluxProcessRuleActions.IsSystemProcessPath("/Applications/Safari.app/Contents/MacOS/Safari")).IsFalse();

        var rule = V2FluxProcessRuleActions.BuildProcessFolderRule(
            "/Applications/Foo.app/Contents/MacOS/Foo",
            "DIRECT",
            UserRulePlacement.Top);
        await Assert.That(rule).IsNotNull();
        await Assert.That(rule!.Value).Contains("/Applications/Foo.app");
        await Assert.That(rule.Value).DoesNotContain("Contents/MacOS");
    }
}
