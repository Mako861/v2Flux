#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using v2rayN.Desktop.Common;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxTrayPopupWindow : Window
{
    private sealed record SubChoice(string Id, string Label, SubItem? Model)
    {
        public override string ToString() => Label;
    }

    private sealed record ServerChoice(string IndexId, string Label)
    {
        public override string ToString() => Label;
    }

    public const int ServerPageSize = 50;

    private readonly Application _app = null!;
    private readonly EventHandler _onAddFromClipboard = null!;
    private readonly EventHandler _onExit = null!;
    private bool _updatingUi;
    private bool _switchingServer;
    private bool _allowClose;
    private int _serverPageIndex;
    private string? _serverPageSubId;
    private bool _userSelectedServerPage;
    private DateTimeOffset _lastDeactivatedHideUtc = DateTimeOffset.MinValue;
    private Action? _cancelPendingSubRefresh;

    // Avalonia XAML loader requires a public parameterless constructor.
    public V2FluxTrayPopupWindow()
    {
        InitializeComponent();
        imgTrayLogo.Source = V2FluxWindowChrome.GetBrandIcon(48);
    }

    public V2FluxTrayPopupWindow(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        _app = app;
        _onAddFromClipboard = onAddFromClipboard;
        _onExit = onExit;

        InitializeComponent();
        imgTrayLogo.Source = V2FluxWindowChrome.GetBrandIcon(48);

        btnTrayClose.Click += (_, _) => Hide();
        togTrayTun.IsCheckedChanged += TogTrayTun_IsCheckedChanged;
        btnTrayRules.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("rule");
            RefreshState();
        });
        btnTrayGlobal.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("global");
            RefreshState();
        });
        cmbTraySub.SelectionChanged += CmbTraySub_SelectionChanged;
        cmbTrayServer.SelectionChanged += CmbTrayServer_SelectionChanged;

        btnTrayDisarmKs.Click += (_, _) => V2FluxUiAction.Dispatch(() =>
            V2FluxKillSwitchUiActions.DisarmAsync([btnTrayDisarmKs], RefreshState));

        btnTrayKs.Click += (_, _) =>
        {
            StatusBarViewModel.Instance.ToggleKillSwitchCmd.ExecuteSafe(
                "Tray.ToggleKillSwitch",
                _ => Dispatcher.UIThread.Post(RefreshState));
        };

        btnTrayImport.Click += (_, _) =>
        {
            Hide();
            _onAddFromClipboard.Invoke(this, EventArgs.Empty);
        };

        btnTrayUpdate.Click += (_, _) =>
        {
            Hide();
            StatusBarViewModel.Instance.SubUpdateCmd.ExecuteSafe("Tray.SubUpdate");
        };

        btnTrayDiag.Click += (_, _) =>
        {
            Hide();
            StatusBarViewModel.Instance.ExportDiagnosticLogCmd.ExecuteSafe("Tray.ExportDiag");
        };

        btnTrayOpen.Click += (_, _) =>
        {
            Hide();
            if ((_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw)
            {
                mw.ShowHideWindow(true);
            }
        };

        btnTrayExit.Click += (_, _) =>
        {
            Hide();
            _onExit.Invoke(this, EventArgs.Empty);
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Hide();
                e.Handled = true;
            }
        };

        Deactivated += (_, _) =>
        {
            if (cmbTraySub.IsDropDownOpen || cmbTrayServer.IsDropDownOpen)
            {
                return;
            }
            _lastDeactivatedHideUtc = DateTimeOffset.UtcNow;
            Hide();
        };

        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                PositionNearTray();
            }
        };

        Loc.Watch(this, RefreshState);
    }

    public void ForceClose()
    {
        _cancelPendingSubRefresh?.Invoke();
        _cancelPendingSubRefresh = null;
        _allowClose = true;
        Close();
    }

    internal static bool ShouldSuppressReopen(bool isVisible, DateTimeOffset lastDeactivatedHideUtc, DateTimeOffset nowUtc, TimeSpan threshold)
        => !isVisible && lastDeactivatedHideUtc != DateTimeOffset.MinValue && (nowUtc - lastDeactivatedHideUtc) <= threshold;

    internal bool WasHiddenByDeactivateWithin(TimeSpan threshold, DateTimeOffset? nowUtc = null)
        => ShouldSuppressReopen(IsVisible, _lastDeactivatedHideUtc, nowUtc ?? DateTimeOffset.UtcNow, threshold);

    public static (int PageIndex, int PageCount, int StartIndex, int Count) ComputeServerPageRange(
        int totalCount, int pageSize, int requestedPage, int activeIndex, bool followActive)
    {
        if (totalCount <= 0 || pageSize <= 0)
        {
            return (0, 0, 0, 0);
        }
        var pageCount = (totalCount + pageSize - 1) / pageSize;
        var page = followActive && activeIndex >= 0 ? activeIndex / pageSize : requestedPage;
        page = Math.Clamp(page, 0, pageCount - 1);
        var start = page * pageSize;
        var count = Math.Min(pageSize, totalCount - start);
        return (page, pageCount, start, count);
    }

    public void ShowNearTray()
    {
        _lastDeactivatedHideUtc = DateTimeOffset.MinValue;
        _userSelectedServerPage = false;
        RefreshState();
        PositionNearTray();
        Show();
        Dispatcher.UIThread.Post(() =>
        {
            PositionNearTray();
            Activate();
        }, DispatcherPriority.Loaded);
    }

    public void RefreshState()
    {
        var status = StatusBarViewModel.Instance;
        var mainVm = (_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw
            ? mw.ViewModel
            : null;
        var pvm = mainVm?.ProfilesViewModel;
        var config = ConfigTextHandler.Config;

        _updatingUi = true;
        try
        {
            // Status
            var isArmed = V2FluxHost.Guard.IsHardKillSwitchArmed;
            if (isArmed)
            {
                txtTrayStatus.Text = Loc.Get("V2F_TrayBlocked");
            }
            else if (status.EnableTun)
            {
                var active = pvm?.ProfileItems.FirstOrDefault(p => p.IsActive);
                var activeName = active is not null
                    ? V2FluxDisplayHelpers.StripLeadingFlag(active.Remarks)
                    : V2FluxDisplayHelpers.StripLeadingFlag(status.RunningServerDisplay);
                txtTrayStatus.Text = string.IsNullOrWhiteSpace(activeName) || activeName == "-"
                    ? (Loc.Get("V2F_TrayOn"))
                    : (Loc.Format("V2F_TrayProfile", activeName));
            }
            else
            {
                txtTrayStatus.Text = Loc.Get("V2F_S379");
            }

            togTrayTun.IsChecked = status.EnableTun;
            rowTrayMode.IsVisible = status.IsV2FluxRoutingMode;
            btnTrayRules.Classes.Set("active", !status.IsV2FluxGlobalMode);
            btnTrayGlobal.Classes.Set("active", status.IsV2FluxGlobalMode);

            btnTrayDisarmKs.IsVisible = isArmed;
            btnTrayKs.Content = status.KillSwitchOn
                ? (Loc.Get("V2F_TrayKill"))
                : (Loc.Get("V2F_S384"));

            // Subscriptions ComboBox
            var subChoices = new List<SubChoice>();
            SubChoice? selectedSubChoice = null;
            if (pvm is not null)
            {
                var activeSubId = config.SubIndexId ?? string.Empty;
                foreach (var sub in pvm.SubItems)
                {
                    var label = string.IsNullOrEmpty(sub.Id)
                        ? (Loc.Get("V2F_S066"))
                        : (string.IsNullOrWhiteSpace(sub.Remarks) ? sub.Id : sub.Remarks);
                    var choice = new SubChoice(sub.Id ?? string.Empty, label, sub);
                    subChoices.Add(choice);
                    if (string.Equals(activeSubId, choice.Id, StringComparison.Ordinal))
                    {
                        selectedSubChoice = choice;
                    }
                }
            }
            cmbTraySub.ItemsSource = subChoices;
            cmbTraySub.SelectedItem = selectedSubChoice ?? subChoices.FirstOrDefault();
            cmbTraySub.IsEnabled = subChoices.Count > 0;

            // Servers ComboBox (paginated tabs when > ServerPageSize)
            var srvChoices = new List<ServerChoice>();
            ServerChoice? selectedSrvChoice = null;
            var currentSubId = config.SubIndexId ?? string.Empty;
            if (!string.Equals(_serverPageSubId, currentSubId, StringComparison.Ordinal))
            {
                _serverPageSubId = currentSubId;
                _userSelectedServerPage = false;
            }
            if (pvm is not null)
            {
                var allProfiles = pvm.ProfileItems.ToList();
                var activeIndex = allProfiles.FindIndex(p => p.IsActive);
                var range = ComputeServerPageRange(
                    allProfiles.Count,
                    ServerPageSize,
                    _serverPageIndex,
                    activeIndex,
                    followActive: !_userSelectedServerPage);
                _serverPageIndex = range.PageIndex;

                pnlTrayServerPages.Children.Clear();
                svTrayServerPages.IsVisible = range.PageCount > 1;
                if (range.PageCount > 1)
                {
                    for (var page = 0; page < range.PageCount; page++)
                    {
                        var pageIndex = page;
                        var pStart = page * ServerPageSize + 1;
                        var pEnd = Math.Min(allProfiles.Count, (page + 1) * ServerPageSize);
                        var btn = new Button
                        {
                            Content = $"{pStart}–{pEnd}",
                            Padding = new Avalonia.Thickness(7, 2),
                            FontSize = 11,
                        };
                        btn.Classes.Add("v2f-nav-tab");
                        if (page == range.PageIndex)
                        {
                            btn.Classes.Add("active");
                        }
                        btn.Click += (_, _) =>
                        {
                            _serverPageIndex = pageIndex;
                            _userSelectedServerPage = true;
                            RefreshState();
                        };
                        pnlTrayServerPages.Children.Add(btn);
                    }
                }

                for (var i = range.StartIndex; i < range.StartIndex + range.Count; i++)
                {
                    var profile = allProfiles[i];
                    var name = V2FluxDisplayHelpers.StripLeadingFlag(profile.Remarks);
                    if (string.IsNullOrWhiteSpace(name)) name = profile.Address ?? Loc.Get("V2F_S150");
                    if (profile.Delay > 0) name = Loc.Format("V2F_TrayDelay", name, profile.Delay);
                    var choice = new ServerChoice(profile.IndexId, name);
                    srvChoices.Add(choice);
                    if (profile.IsActive)
                    {
                        selectedSrvChoice = choice;
                    }
                }
            }
            else
            {
                pnlTrayServerPages.Children.Clear();
                svTrayServerPages.IsVisible = false;
            }
            cmbTrayServer.ItemsSource = srvChoices;
            cmbTrayServer.SelectedItem = selectedSrvChoice;
            cmbTrayServer.IsEnabled = srvChoices.Count > 0;
        }
        finally
        {
            _updatingUi = false;
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    private static PixelPoint? TryGetCursorPosition()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            return GetCursorPos(out var pt) ? new PixelPoint(pt.X, pt.Y) : null;
        }
        catch
        {
            return null;
        }
    }

    public static PixelPoint ComputePopupPosition(PixelRect bounds, PixelRect workingArea, int popupWidth, int popupHeight, int margin)
        => ComputePopupPosition(bounds, workingArea, popupWidth, popupHeight, margin, anchorPos: null);

    public static PixelPoint ComputePopupPosition(PixelRect bounds, PixelRect workingArea, int popupWidth, int popupHeight, int margin, PixelPoint? anchorPos)
        => ComputePopupPosition(bounds, workingArea, popupWidth, popupHeight, margin, anchorPos, OperatingSystem.IsMacOS());

    public static PixelPoint ComputePopupPosition(PixelRect bounds, PixelRect workingArea, int popupWidth, int popupHeight, int margin, PixelPoint? anchorPos, bool isMacOs)
    {
        var bottomInset = Math.Max(0, bounds.Bottom - workingArea.Bottom);
        var topInset = Math.Max(0, workingArea.Y - bounds.Y);
        var leftInset = Math.Max(0, workingArea.X - bounds.X);
        var rightInset = Math.Max(0, bounds.Right - workingArea.Right);

        var maxInset = Math.Max(Math.Max(bottomInset, topInset), Math.Max(leftInset, rightInset));

        int rawX;
        int rawY;
        if (isMacOs || (maxInset > 0 && topInset == maxInset))
        {
            // macOS status bar icons always live in the top menu bar, even when the Dock creates a larger bottom/side inset.
            rawX = anchorPos is { } a ? a.X - (popupWidth / 2) : workingArea.Right - popupWidth - margin;
            rawY = workingArea.Y + margin;
        }
        else if (maxInset > 0 && leftInset == maxInset)
        {
            rawX = workingArea.X + margin;
            rawY = anchorPos is { } a ? a.Y - popupHeight + 18 : workingArea.Bottom - popupHeight - margin;
        }
        else if (maxInset > 0 && rightInset == maxInset)
        {
            rawX = workingArea.Right - popupWidth - margin;
            rawY = anchorPos is { } a ? a.Y - popupHeight + 18 : workingArea.Bottom - popupHeight - margin;
        }
        else
        {
            // Bottom or auto-hidden taskbar: hug right against the taskbar edge near the clicked icon.
            rawX = anchorPos is { } a ? a.X - (popupWidth / 2) : workingArea.Right - popupWidth - margin;
            rawY = workingArea.Bottom - popupHeight - margin;
        }

        var minX = workingArea.X + margin;
        var maxX = Math.Max(minX, workingArea.Right - popupWidth - margin);
        var minY = workingArea.Y + margin;
        var maxY = Math.Max(minY, workingArea.Bottom - popupHeight - margin);

        return new PixelPoint(Math.Clamp(rawX, minX, maxX), Math.Clamp(rawY, minY, maxY));
    }

    private void PositionNearTray()
    {
        var anchor = TryGetCursorPosition();
        var mainWindow = (_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var screen = (anchor is { } pt ? Screens.ScreenFromPoint(pt) : null)
            ?? (mainWindow is not null ? Screens.ScreenFromWindow(mainWindow) : null)
            ?? Screens.Primary
            ?? Screens.All.FirstOrDefault();
        if (screen is null)
        {
            return;
        }

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var w = (int)Math.Ceiling((Bounds.Width > 0 ? Bounds.Width : Width) * scaling);
        var h = (int)Math.Ceiling((Bounds.Height > 0 ? Bounds.Height : 420) * scaling);
        var margin = (int)Math.Ceiling(2 * scaling);

        Position = ComputePopupPosition(screen.Bounds, screen.WorkingArea, w, h, margin, anchor);
    }

    private void TogTrayTun_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingUi)
        {
            return;
        }
        var target = togTrayTun.IsChecked == true;
        var status = StatusBarViewModel.Instance;
        if (status.EnableTun != target)
        {
            status.EnableTun = target;
        }
        RefreshState();
    }

    private void CmbTraySub_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || cmbTraySub.SelectedItem is not SubChoice choice || choice.Model is null)
        {
            return;
        }
        var mainVm = (_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw
            ? mw.ViewModel
            : null;
        if (mainVm?.ProfilesViewModel is { } profilesVm)
        {
            _cancelPendingSubRefresh?.Invoke();
            _cancelPendingSubRefresh = null;
            var items = profilesVm.ProfileItems;
            System.Collections.Specialized.NotifyCollectionChangedEventHandler? handler = null;
            DispatcherTimer? fallbackTimer = null;
            var completed = 0;
            void Cleanup()
            {
                fallbackTimer?.Stop();
                if (handler is not null)
                {
                    items.CollectionChanged -= handler;
                }
            }
            void CancelPending()
            {
                if (Interlocked.Exchange(ref completed, 1) == 0)
                {
                    Cleanup();
                }
            }
            void Complete()
            {
                if (Interlocked.Exchange(ref completed, 1) != 0)
                {
                    return;
                }
                Cleanup();
                _cancelPendingSubRefresh = null;
                Dispatcher.UIThread.Post(RefreshState);
            }
            _cancelPendingSubRefresh = CancelPending;
            handler = (_, args) =>
            {
                if (args.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Reset || items.Count > 0)
                {
                    Complete();
                }
            };
            items.CollectionChanged += handler;
            profilesVm.SelectedSub = choice.Model;
            if (Volatile.Read(ref completed) == 0)
            {
                fallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                fallbackTimer.Tick += (_, _) => Complete();
                fallbackTimer.Start();
            }
        }
    }

    private void CmbTrayServer_SelectionChanged(object? sender, SelectionChangedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_updatingUi || cmbTrayServer.SelectedItem is not ServerChoice choice)
        {
            return;
        }
        if (_switchingServer)
        {
            Dispatcher.UIThread.Post(RefreshState);
            return;
        }
        var mainVm = (_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw
            ? mw.ViewModel
            : null;
        if (mainVm?.ProfilesViewModel is null)
        {
            return;
        }
        _switchingServer = true;
        try
        {
            await mainVm.ProfilesViewModel.SetDefaultServer(choice.IndexId);
            _userSelectedServerPage = false;
            RefreshState();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxTrayPopupWindow.SwitchServer", ex);
        }
        finally
        {
            _switchingServer = false;
        }
    });
}
