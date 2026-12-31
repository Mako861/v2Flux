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
            var originalSpeed = config.GuiItem.DisplayRealTimeSpeed;
            config.V2FluxItem.HideHomeTraffic = false;
            config.GuiItem.DisplayRealTimeSpeed = true;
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
                config.GuiItem.DisplayRealTimeSpeed = originalSpeed;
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
            var config = ConfigTextHandler.Config;
            var originalSpeed = config.GuiItem.DisplayRealTimeSpeed;
            config.GuiItem.DisplayRealTimeSpeed = true;
            try
            {
                var before = config.V2FluxItem.HideHomeTraffic;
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
            }
            finally
            {
                config.GuiItem.DisplayRealTimeSpeed = originalSpeed;
            }
        });
    }

    [Test]
    public async Task TrafficPanelIsHiddenWhenStatisticsAndRealTimeSpeedAreDisabled()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var config = ConfigTextHandler.Config;
            var origStats = config.GuiItem.EnableStatistics;
            var origSpeed = config.GuiItem.DisplayRealTimeSpeed;
            var origHide = config.V2FluxItem.HideHomeTraffic;
            config.GuiItem.EnableStatistics = false;
            config.GuiItem.DisplayRealTimeSpeed = false;
            config.V2FluxItem.HideHomeTraffic = false;
            var home = new V2FluxHomeView();
            var host = new Window { Content = home, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                var panel = home.FindControl<Panel>("panelTrafficHost")!;
                if (panel.IsVisible)
                {
                    throw new InvalidOperationException("Traffic panel must be hidden when real-time speed is disabled.");
                }

                config.GuiItem.EnableStatistics = true;
                home.ReloadTrafficVisibility();
                if (panel.IsVisible)
                {
                    throw new InvalidOperationException("Traffic panel must stay hidden when only statistics saving is enabled.");
                }

                config.GuiItem.EnableStatistics = false;
                config.GuiItem.DisplayRealTimeSpeed = true;
                home.ReloadTrafficVisibility();
                if (!panel.IsVisible)
                {
                    throw new InvalidOperationException("Traffic panel must appear when real-time speed is enabled.");
                }
            }
            finally
            {
                host.Close();
                config.GuiItem.EnableStatistics = origStats;
                config.GuiItem.DisplayRealTimeSpeed = origSpeed;
                config.V2FluxItem.HideHomeTraffic = origHide;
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
                // Reattachment also refreshes localized text on existing cards.
                var beforeSpeedChange = notifications;
                b.SpeedVal = "reopened";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                if (notifications != beforeSpeedChange + 1)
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

    [Test]
    public async Task ServerCardShowsUdpMarkerAndFormattedSpeedWithoutClobberingPing()
    {
        await HeadlessUiSession.RunAsync(() =>
        {
            var prevLang = v2rayN.Desktop.Common.V2FluxLocalization.CurrentLanguage;
            try
            {
                v2rayN.Desktop.Common.V2FluxLocalization.Apply("ru");
                var profile = new ProfileItemModel
                {
                    IndexId = "udp-test",
                    Remarks = "DE Node",
                    ConfigType = ServiceLib.Enums.EConfigType.VLESS,
                    Delay = 45,
                    UdpDelay = 62,
                    SpeedVal = "12.4"
                };
                var row = new ServerCardRow(profile, false, _ => Avalonia.Media.Brushes.Gray);
                if (row.PingText != "45 мс" || !row.HasUdp || row.UdpText != "UDP ✓" || row.SpeedText != "↓ 12.4 МБ/с")
                {
                    throw new InvalidOperationException($"Unexpected RU card state: ping='{row.PingText}', udp='{row.UdpText}', speed='{row.SpeedText}'.");
                }

                v2rayN.Desktop.Common.V2FluxLocalization.Apply("en");
                row.UpdatePing(_ => Avalonia.Media.Brushes.Gray);
                row.UpdateUdp(_ => Avalonia.Media.Brushes.Gray);
                row.UpdateSpeed();
                if (row.SpeedText != "↓ 12.4 MB/s" || row.UdpText != "UDP ✓")
                {
                    throw new InvalidOperationException($"Unexpected EN card state: udp='{row.UdpText}', speed='{row.SpeedText}'.");
                }

                profile.UdpDelay = -1;
                row.UpdateUdp(_ => Avalonia.Media.Brushes.Gray);
                if (row.PingText != "45 ms" || !row.HasUdp || row.UdpText != "UDP ✕")
                {
                    throw new InvalidOperationException($"Failed UDP must not clobber ping: ping='{row.PingText}', udp='{row.UdpText}'.");
                }
            }
            finally
            {
                v2rayN.Desktop.Common.V2FluxLocalization.Apply(prevLang);
            }
        });
    }

    [Test]
    public async Task HidingTrafficPanelStopsSamplerAndIgnoresSpeedUpdates()
    {
        await HeadlessUiSession.RunAsync(async () =>
        {
            var config = ConfigTextHandler.Config;
            var origSpeed = config.GuiItem.DisplayRealTimeSpeed;
            var origHide = config.V2FluxItem.HideHomeTraffic;
            var status = ServiceLib.ViewModels.StatusBarViewModel.Instance;
            var origProxy = status.SpeedProxyDisplay;
            var origDirect = status.SpeedDirectDisplay;

            config.GuiItem.DisplayRealTimeSpeed = true;
            config.V2FluxItem.HideHomeTraffic = false;

            var home = new V2FluxHomeView(edit =>
            {
                edit(config);
                return Task.FromResult(0);
            }, _ => { });
            var host = new Window { Content = home, Width = 1280, Height = 800 };
            try
            {
                host.Show();
                host.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                var polyDown = home.FindControl<Avalonia.Controls.Shapes.Polyline>("polyTrafficDown")!;
                var polyUp = home.FindControl<Avalonia.Controls.Shapes.Polyline>("polyTrafficUp")!;
                var txtProxy = home.FindControl<TextBlock>("txtSpeedProxy")!;
                var txtDirect = home.FindControl<TextBlock>("txtSpeedDirect")!;

                home.AddTrafficSample(1024, 2048);
                home.AddTrafficSample(2048, 4096);
                if (polyDown.Points.Count != 2 || polyUp.Points.Count != 2)
                {
                    throw new InvalidOperationException("Expected traffic chart points while panel is expanded.");
                }

                await home.SetTrafficHiddenAsync(true);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                if (home.IsTrafficSamplerRunning)
                {
                    throw new InvalidOperationException("Traffic sampler must stop when the traffic card is hidden.");
                }

                if (polyDown.Points.Count != 0 || polyUp.Points.Count != 0)
                {
                    throw new InvalidOperationException("Hidden traffic card must clear chart polyline points.");
                }

                var proxyBefore = txtProxy.Text;
                var directBefore = txtDirect.Text;
                status.SpeedProxyDisplay = "999 МБ/с";
                status.SpeedDirectDisplay = "888 МБ/с";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

                if (txtProxy.Text != proxyBefore || txtDirect.Text != directBefore)
                {
                    throw new InvalidOperationException($"Hidden traffic card must ignore SpeedProxy/Direct updates: got '{txtProxy.Text}' / '{txtDirect.Text}'.");
                }
            }
            finally
            {
                host.Close();
                config.GuiItem.DisplayRealTimeSpeed = origSpeed;
                config.V2FluxItem.HideHomeTraffic = origHide;
                status.SpeedProxyDisplay = origProxy;
                status.SpeedDirectDisplay = origDirect;
            }
        });
    }
}
