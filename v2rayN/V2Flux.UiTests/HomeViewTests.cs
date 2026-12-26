using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Dto;
using v2rayN.Desktop.Views.V2Flux;

namespace V2Flux.UiTests;

[NotInParallel]
public class HomeViewTests
{
    [Test]
    public async Task FailedTrafficSaveKeepsTheCardAndRetrySurvivesReopening()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ConfigTextHandler.Config;
            var original = config.V2FluxItem.HideHomeTraffic;
            config.V2FluxItem.HideHomeTraffic = false;
            var writes = 0;
            var errors = new List<string>();
            var home = new V2FluxHomeView(edit =>
            {
                if (++writes == 1)
                {
                    return Task.FromResult(-1);
                }
                edit(config);
                return Task.FromResult(0);
            }, errors.Add);
            var host = new Window { Content = home, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var hide = home.FindControl<Button>("btnHideTraffic")!;
                var show = home.FindControl<Button>("btnShowTraffic")!;
                var expanded = home.FindControl<Border>("cardTrafficExpanded")!;
                var collapsed = home.FindControl<Border>("cardTrafficCollapsed")!;
                hide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (config.V2FluxItem.HideHomeTraffic || collapsed.IsVisible || !expanded.IsVisible ||
                    !hide.IsEnabled || errors.Count != 1 || string.IsNullOrWhiteSpace(errors[0]))
                {
                    throw new InvalidOperationException("Failed write must keep the original card and allow retry.");
                }
                hide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!config.V2FluxItem.HideHomeTraffic || !collapsed.IsVisible || expanded.IsVisible)
                {
                    throw new InvalidOperationException("Successful retry did not hide traffic.");
                }
                host.Content = null;
                host.UpdateLayout();
                host.Content = home;
                host.UpdateLayout();
                if (!collapsed.IsVisible || writes != 2)
                {
                    throw new InvalidOperationException("Reopening Home changed the saved state.");
                }
                show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (writes != 3 || !expanded.IsVisible || config.V2FluxItem.HideHomeTraffic)
                {
                    throw new InvalidOperationException("Showing the card must perform exactly one write.");
                }
                host.Content = null;
                host.UpdateLayout();
                config.V2FluxItem.HideHomeTraffic = true;
                host.Content = home;
                host.UpdateLayout();
                if (!collapsed.IsVisible || writes != 3)
                {
                    throw new InvalidOperationException("Home must pick up settings changed while away.");
                }
            }
            finally
            {
                host.Close();
                config.V2FluxItem.HideHomeTraffic = original;
            }
        });
    }

    [Test]
    public async Task TrafficWriteDoesNotPublishEarlyOrAcceptDoubleClicks()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            var home = new V2FluxHomeView(_ =>
            {
                writes++;
                return pending.Task;
            }, _ => { });
            var before = ConfigTextHandler.Config.V2FluxItem.HideHomeTraffic;
            var collapsed = home.FindControl<Border>("cardTrafficCollapsed")!;
            var first = home.SetTrafficHiddenAsync(!before);
            var second = home.SetTrafficHiddenAsync(!before);
            var unchanged = collapsed.IsVisible == before && !home.FindControl<Button>("btnHideTraffic")!.IsEnabled;
            pending.SetResult(-1);
            await Task.WhenAll(first, second);
            if (!unchanged || writes != 1 || collapsed.IsVisible != before)
            {
                throw new InvalidOperationException("In-flight traffic edits must not be duplicated or published.");
            }
        });
    }

    [Test]
    public async Task RebuildingAndReopeningKeepSelectionWithoutUpdatingObsoleteRows()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var home = new V2FluxHomeView();
            var host = new Window { Content = home, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var list = home.FindControl<ListBox>("lstServerCards")!;
                var a = new ProfileItemModel { IndexId = "a", Remarks = "A" };
                var b = new ProfileItemModel { IndexId = "b", Remarks = "B" };
                var notifications = 0;
                void Rebuild(ProfileItemModel[] items)
                {
                    home.RefreshServerCards(items, "b", true, false);
                    if (list.SelectedItem is not ServerCardRow row || row.Profile != b)
                    {
                        throw new InvalidOperationException("Selection must follow the profile ID.");
                    }
                    row.PropertyChanged += (_, change) =>
                    {
                        if (change.PropertyName == nameof(ServerCardRow.SpeedText))
                        {
                            notifications++;
                        }
                    };
                }

                Rebuild([a, b]);
                b.SpeedVal = "old";
                Rebuild([b, a]);
                b.SpeedVal = "new";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (notifications != 1)
                {
                    throw new InvalidOperationException($"Expected one current row update, got {notifications}.");
                }
                host.Content = null;
                b.SpeedVal = "detached";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (notifications != 1)
                {
                    throw new InvalidOperationException("Detached rows still receive updates.");
                }
                host.Content = home;
                host.UpdateLayout();
                Rebuild([a, b]);
                b.SpeedVal = "reopened";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (notifications != 2)
                {
                    throw new InvalidOperationException("Reopening must create exactly one subscription.");
                }
            }
            finally
            {
                host.Close();
            }
        });
    }
}
