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

    private readonly Application _app = null!;
    private readonly EventHandler _onAddFromClipboard = null!;
    private readonly EventHandler _onExit = null!;
    private bool _updatingUi;
    private bool _switchingServer;
    private bool _allowClose;
    private DateTimeOffset _lastDeactivatedHideUtc = DateTimeOffset.MinValue;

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
        btnTrayRules.Click += async (_, _) =>
        {
            await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("rule");
            RefreshState();
        };
        btnTrayGlobal.Click += async (_, _) =>
        {
            await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("global");
            RefreshState();
        };
        cmbTraySub.SelectionChanged += CmbTraySub_SelectionChanged;
        cmbTrayServer.SelectionChanged += CmbTrayServer_SelectionChanged;

        btnTrayDisarmKs.Click += async (_, _) =>
        {
            btnTrayDisarmKs.IsEnabled = false;
            try
            {
                var result = await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
                NoticeManager.Instance.Enqueue(result.Success
                    ? Loc.Get("V2F_KillOff")
                    : Loc.Format("V2F_KillOffFailed", result.Msg));
            }
            catch (Exception ex)
            {
                NoticeManager.Instance.Enqueue(Loc.Format("V2F_KillOffFailed", ex.Message));
            }
            finally
            {
                btnTrayDisarmKs.IsEnabled = true;
                StatusBarViewModel.Instance.RefreshKillSwitchStatus();
                StatusBarViewModel.Instance.RefreshHealth();
                RefreshState();
            }
        };

        btnTrayKs.Click += (_, _) =>
        {
            _ = StatusBarViewModel.Instance.ToggleKillSwitchCmd.Execute()
                .Subscribe(_ => Dispatcher.UIThread.Post(RefreshState));
        };

        btnTrayImport.Click += (_, _) =>
        {
            Hide();
            _onAddFromClipboard.Invoke(this, EventArgs.Empty);
        };

        btnTrayUpdate.Click += (_, _) =>
        {
            Hide();
            _ = StatusBarViewModel.Instance.SubUpdateCmd.Execute().Subscribe(_ => { });
        };

        btnTrayDiag.Click += (_, _) =>
        {
            Hide();
            _ = StatusBarViewModel.Instance.ExportDiagnosticLogCmd.Execute().Subscribe(_ => { });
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

        Loc.Watch(this, RefreshState);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    internal static bool ShouldSuppressReopen(bool isVisible, DateTimeOffset lastDeactivatedHideUtc, DateTimeOffset nowUtc, TimeSpan threshold)
        => !isVisible && lastDeactivatedHideUtc != DateTimeOffset.MinValue && (nowUtc - lastDeactivatedHideUtc) <= threshold;

    internal bool WasHiddenByDeactivateWithin(TimeSpan threshold, DateTimeOffset? nowUtc = null)
        => ShouldSuppressReopen(IsVisible, _lastDeactivatedHideUtc, nowUtc ?? DateTimeOffset.UtcNow, threshold);

    public void ShowNearTray()
    {
        _lastDeactivatedHideUtc = DateTimeOffset.MinValue;
        RefreshState();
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

            // Servers ComboBox
            var srvChoices = new List<ServerChoice>();
            ServerChoice? selectedSrvChoice = null;
            if (pvm is not null)
            {
                var list = pvm.ProfileItems.Take(50).ToList();
                var active = pvm.ProfileItems.FirstOrDefault(p => p.IsActive);
                if (active is not null && list.All(p => p.IndexId != active.IndexId))
                {
                    list.Insert(0, active);
                }
                foreach (var profile in list)
                {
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
            cmbTrayServer.ItemsSource = srvChoices;
            cmbTrayServer.SelectedItem = selectedSrvChoice ?? srvChoices.FirstOrDefault();
            cmbTrayServer.IsEnabled = srvChoices.Count > 0;
        }
        finally
        {
            _updatingUi = false;
        }
    }

    public static PixelPoint ComputePopupPosition(PixelRect bounds, PixelRect workingArea, int popupWidth, int popupHeight, int margin)
    {
        var bottomInset = Math.Max(0, bounds.Bottom - workingArea.Bottom);
        var topInset = Math.Max(0, workingArea.Y - bounds.Y);
        var leftInset = Math.Max(0, workingArea.X - bounds.X);
        var rightInset = Math.Max(0, bounds.Right - workingArea.Right);

        var maxInset = Math.Max(Math.Max(bottomInset, topInset), Math.Max(leftInset, rightInset));

        int rawX;
        int rawY;
        if (maxInset > 0 && topInset == maxInset)
        {
            rawX = workingArea.Right - popupWidth - margin;
            rawY = workingArea.Y + margin;
        }
        else if (maxInset > 0 && leftInset == maxInset)
        {
            rawX = workingArea.X + margin;
            rawY = workingArea.Bottom - popupHeight - margin;
        }
        else
        {
            // Bottom or right (or auto-hidden) taskbar anchors bottom-right.
            rawX = workingArea.Right - popupWidth - margin;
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
        var mainWindow = (_app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        var screen = (mainWindow is not null ? Screens.ScreenFromWindow(mainWindow) : null)
            ?? Screens.Primary
            ?? Screens.All.FirstOrDefault();
        if (screen is null)
        {
            return;
        }

        var scaling = screen.Scaling > 0 ? screen.Scaling : 1.0;
        var w = (int)Math.Ceiling((Bounds.Width > 0 ? Bounds.Width : Width) * scaling);
        var h = (int)Math.Ceiling((Bounds.Height > 0 ? Bounds.Height : 460) * scaling);
        var margin = (int)Math.Ceiling(10 * scaling);

        Position = ComputePopupPosition(screen.Bounds, screen.WorkingArea, w, h, margin);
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
        if (mainVm?.ProfilesViewModel is not null)
        {
            mainVm.ProfilesViewModel.SelectedSub = choice.Model;
            DispatcherTimer.RunOnce(RefreshState, TimeSpan.FromMilliseconds(200));
        }
    }

    private async void CmbTrayServer_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || _switchingServer || cmbTrayServer.SelectedItem is not ServerChoice choice)
        {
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
    }
}
