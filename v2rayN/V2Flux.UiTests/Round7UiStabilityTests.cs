using System.Reflection;
using ReactiveUI;
using ReactiveUI.Primitives;
using v2rayN.Desktop.Common;

namespace V2Flux.UiTests;

public class Round7UiStabilityTests
{
    [Test]
    public async Task ExecuteSafeHandlesCommandExceptionsWithoutThrowing()
    {
        var failing = ReactiveCommand.CreateFromTask<RxVoid, RxVoid>(
            _ => Task.FromException<RxVoid>(new InvalidOperationException("boom")));
        var executed = false;
        var succeeding = ReactiveCommand.Create(() => { executed = true; });

        failing.ExecuteSafe("Round7Test.Failing");
        succeeding.ExecuteSafe("Round7Test.Succeeding");
        await Task.Delay(50);

        await Assert.That(executed).IsTrue();
    }

    [Test]
    public async Task ProcessIconProviderDefinesBoundedCache()
    {
        var maxField = typeof(V2FluxProcessIconProvider).GetProperty("MaxCacheSize", BindingFlags.Static | BindingFlags.NonPublic);
        await Assert.That((int)maxField!.GetValue(null)!).IsGreaterThan(0);
        await Assert.That((int)maxField.GetValue(null)!).IsLessThanOrEqualTo(512);
    }

    [Test]
    public async Task LocalizationWatchIsIdempotentOnReusableWindows()
    {
        var source = (await File.ReadAllTextAsync(
            Path.Combine(FindDesktopRoot(), "Common", "V2FluxLocalization.cs"))).ReplaceLineEndings("\n");

        await Assert.That(source).Contains("LanguageChanged -= refresh;\n                LanguageChanged += refresh;");
        await Assert.That(source).Contains("LanguageChanged -= refresh;\n            LanguageChanged += refresh;");
    }

    [Test]
    public async Task MonitoringViewUnsubscribesOnDetachAndCoalescesUpdates()
    {
        var source = await File.ReadAllTextAsync(
            Path.Combine(FindDesktopRoot(), "Views", "V2Flux", "V2FluxMonitoringView.axaml.cs"));

        await Assert.That(source).Contains("DetachedFromVisualTree");
        await Assert.That(source).Contains("UnsubscribeConnections();");
        await Assert.That(source).Contains("Interlocked.Exchange(ref _countUpdatePending, 1)");
    }

    [Test]
    public async Task SettingsViewPreservesPlatformRowHidingAcrossCategorySwitchAndSearch()
    {
        var source = await File.ReadAllTextAsync(
            Path.Combine(FindDesktopRoot(), "Views", "V2Flux", "V2FluxSettingsView.axaml.cs"));

        await Assert.That(source).Contains("IsRowSupportedOnCurrentPlatform(row)");
        await Assert.That(source).Contains("Dispatcher.UIThread.Post(RefreshSubRows)");
    }

    private static string FindDesktopRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "v2rayN.Desktop");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate v2rayN.Desktop directory.");
    }
}
