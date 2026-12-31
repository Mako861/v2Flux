using System.Reflection;
using Avalonia.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;
using ServiceLib.ViewModels;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace V2Flux.UiTests;

[NotInParallel]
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
        await HeadlessUiSession.RunAsync(() =>
        {
            var originalLang = Loc.CurrentLanguage;
            var window = new Window();
            var calls = 0;
            Action refresh = () => calls++;
            try
            {
                Loc.Watch(window, refresh);
                Loc.Watch(window, refresh);
                window.Show();
                calls = 0;
                var nextLang = string.Equals(originalLang, "ru", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
                Loc.Apply(nextLang);
                if (calls != 1)
                {
                    throw new InvalidOperationException($"Expected single callback per language change, got {calls}.");
                }
            }
            finally
            {
                Loc.Apply(originalLang);
                window.Close();
            }
        });
    }

    [Test]
    public async Task MonitoringViewUnsubscribesOnDetachAndCoalescesUpdates()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var view = new V2FluxMonitoringView();
            var vm = new ClashConnectionsViewModel();
            var host = new Window { Content = view };
            try
            {
                view.AttachViews(new Border(), new Border(), new Border(), vm);
                host.Show();
                var count = view.FindControl<TextBlock>("txtConnCount")!;
                vm.ConnectionItems.Add(new());
                vm.ConnectionItems.Add(new());
                var beforeDrain = count.Text;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var afterDrain = count.Text;
                vm.ConnectionItems.Clear();
                host.Content = null;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Assert.That(beforeDrain).IsEqualTo("0");
                await Assert.That(afterDrain).IsEqualTo("2");
                await Assert.That(count.Text).IsEqualTo("2");
                host.Content = view;
                await Assert.That(count.Text).IsEqualTo("0");
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Test]
    public async Task SettingsViewPreservesPlatformRowHidingAcrossCategorySwitchAndSearch()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var view = new V2FluxSettingsView();
            var host = new Window { Content = view };
            try
            {
                host.Show();
                var row = view.FindControl<Border>("rowUwpLoopback")!;
                var search = view.FindControl<TextBox>("txtSettingsSearch")!;
                view.SelectCategory(2);
                view.SelectCategory(3);
                await Assert.That(row.IsVisible).IsEqualTo(OperatingSystem.IsWindows());
                search.Text = "UWP";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Assert.That(row.IsVisible).IsEqualTo(OperatingSystem.IsWindows());
                search.Text = string.Empty;
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                await Assert.That(row.IsVisible).IsEqualTo(OperatingSystem.IsWindows());
            }
            finally
            {
                host.Close();
            }
        });
    }
}
