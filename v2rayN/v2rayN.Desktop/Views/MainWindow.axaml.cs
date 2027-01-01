using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DialogHostAvalonia;
using ServiceLib.Enums;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Manager;
using v2rayN.Desktop.Views.V2Flux;

namespace v2rayN.Desktop.Views;

public partial class MainWindow : WindowBase<MainWindowViewModel>
{
    private sealed class TimerStopDisposable(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    private static Config _config = null!;
    private readonly WindowNotificationManager? _manager;
    private CheckUpdateView? _checkUpdateView;
    private V2FluxBackupAndRestoreView? _backupAndRestoreView;
    private V2FluxSubscriptionWorkflowView? _subscriptionWorkflowView;
    private bool _blCloseByUser;
    private bool _shutdownInProgress;
    private DispatcherTimer? _healthTimer;

    private V2FluxMsgView? _msgView;
    private ClashConnectionsView? _clashConnectionsView;
    private V2FluxClashProxiesView? _clashProxiesView;

    private V2FluxHomeView? _homeView;
    private V2FluxRulesView? _rulesView;
    private V2FluxMonitoringView? _monitoringView;
    private V2FluxSettingsView? _settingsView;
    private V2FluxHelpView? _helpView;

    private int _activeNavIndex;
    private bool _promptingLeaveSettings;
    private bool _isMinimalWindowMode;
    private double _savedFullWidth = 1280;
    private double _savedFullHeight = 800;
    private WindowState _savedFullWindowState = WindowState.Normal;

    public MainWindow()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;
        _manager = new WindowNotificationManager(TopLevel.GetTopLevel(this))
        {
            MaxItems = 3,
            Position = NotificationPosition.TopRight,
            Margin = new Thickness(0, 62, 10, 0)
        };

        txtAppVersion.Text = Utils.GetDisplayVersion();
        imgBrandLogo.Source = V2FluxWindowChrome.GetBrandIcon(48);

        InitThemeMenu();
        InitV2FluxMenu();
        InitWindowChrome();

        KeyDown += MainWindow_KeyDown;
        btnNavHome.Click += (_, _) => SelectNavTab(0);
        btnNavRules.Click += (_, _) => SelectNavTab(1);
        btnNavMonitoring.Click += (_, _) => SelectNavTab(2);
        btnNavSettings.Click += (_, _) => SelectNavTab(3);
        btnNavHelp.Click += (_, _) => SelectNavTab(4);
        btnNavUpdates.Click += (_, _) => SelectNavTab(5);

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null)
            {
                return;
            }

            var status = StatusBarViewModel.Instance;

            // MainWindowViewModel commands
            this.BindCommand(ViewModel, vm => vm.ReloadCmd, v => v.btnReload).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlReloadEnabled, v => v.btnReload.IsEnabled).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.BlNewUpdate, v => v.dotNewUpdate.IsVisible).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OpenTheFileLocationCmd, v => v.miV2FluxOpenFolder).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RebootAsAdminCmd, v => v.miV2FluxRebootAdmin).DisposeWith(disposables);

            // Keep dynamic system tray menu synchronized with live VPN/sub/profile state.
            status.WhenAnyValue(x => x.EnableTun, x => x.KillSwitchOn, x => x.IsV2FluxGlobalMode, x => x.RunningServerDisplay,
                    (tun, ks, global, srv) => (tun, ks, global, srv))
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => (Application.Current as App)?.RequestTrayMenuRefresh())
                .DisposeWith(disposables);

            System.Collections.Specialized.NotifyCollectionChangedEventHandler onTrayCollectionChanged =
                (_, _) => (Application.Current as App)?.RequestTrayMenuRefresh();
            var trayProfiles = ViewModel.ProfilesViewModel;
            trayProfiles.SubItems.CollectionChanged += onTrayCollectionChanged;
            trayProfiles.ProfileItems.CollectionChanged += onTrayCollectionChanged;
            new ActionDisposable(() =>
            {
                trayProfiles.SubItems.CollectionChanged -= onTrayCollectionChanged;
                trayProfiles.ProfileItems.CollectionChanged -= onTrayCollectionChanged;
            }).DisposeWith(disposables);

            // MainWindowViewModel interactions
            ViewModel.ReadTextFromClipboardInteraction.RegisterHandler(async interaction =>
            {
                var result = await AvaUtils.GetClipboardData(this);
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.ScanScreenInteraction.RegisterHandler(async interaction =>
            {
                ShowHideWindow(false);
                await Task.Delay(200);
                var result = QRCodeAvaloniaUtils.CaptureScreen();
                ShowHideWindow(true);
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.BrowseImageFileInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.OpenFileDialog(null);
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            ViewModel.ShowHideWindowInteraction.RegisterHandler(interaction =>
            {
                ShowHideWindow(interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            // Migrated from legacy StatusBarView (CRITICAL for TUN UAC/sudo, clipboard, tray icon & health)
            status.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                await AvaUtils.SetClipboardData(this, interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            status.PasswordInputInteraction.RegisterHandler(async interaction =>
            {
                var result = await PasswordInputAsync();
                interaction.SetOutput(result);
            }).DisposeWith(disposables);

            status.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.ShowYesNo(interaction.Input);
                interaction.SetOutput(result == ButtonResult.Yes);
            }).DisposeWith(disposables);

            status.DispatcherRefreshIconInteraction.RegisterHandler(interaction =>
            {
                Dispatcher.UIThread.Post(RefreshTrayIcon, DispatcherPriority.Default);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            var healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            healthTimer.Tick += (_, _) => status.RefreshHealth();
            _healthTimer = healthTimer;
            healthTimer.Start();
            new TimerStopDisposable(healthTimer).DisposeWith(disposables);
            status.RefreshHealth();

            // PasswordInputInteraction is registered above; only now can we ask
            // for UAC/sudo without silently failing the TUN start.
            status.MarkTunPreflightReady();

            AppEvents.SendSnackMsgRequested
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(content => V2FluxUiAction.Dispatch(() => DelegateSnackMsg(content)))
                .DisposeWith(disposables);

            AppEvents.AppExitRequested
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => StorageUI())
                .DisposeWith(disposables);

            AppEvents.ShutdownRequested
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(Shutdown)
                .DisposeWith(disposables);

            EnsureChildViews();
            SelectNavTab(_activeNavIndex);
            RefreshTrayIcon();
            if (_config.V2FluxItem?.MinimalHomeMode == true)
            {
                ApplyMinimalWindowMode(true);
            }
        });

        if (Utils.IsWindows())
        {
            Title = $"{Global.DisplayName} {Utils.GetDisplayVersion()} – {(Utils.IsAdministrator() ? ResUI.RunAsAdmin : ResUI.NotRunAsAdmin)}";

            if (!Design.IsDesignMode)
            {
                ThreadPool.RegisterWaitForSingleObject(Program.ProgramStarted, OnProgramStarted, null, -1, false);
                HotkeyManager.Instance.Init(_config, OnHotkeyHandler);
                V2FluxWindowsRestartManager.RegisterForOsShutdownRestart();
            }
        }
        else
        {
            Title = $"{Global.DisplayName} {Utils.GetDisplayVersion()}";
        }

        if (_config.UiItem.AutoHideStartup && Utils.IsWindows())
        {
            WindowState = WindowState.Minimized;
        }
    }

    #region Event

    private void OnProgramStarted(object? state, bool timeout)
    {
        Dispatcher.UIThread.Post(() => ShowHideWindow(true), DispatcherPriority.Default);
    }

    private async Task DelegateSnackMsg(string content)
    {
        _manager?.Show(new Avalonia.Controls.Notifications.Notification(null, content, NotificationType.Information));
        await Task.CompletedTask;
    }

    private void OnHotkeyHandler(EGlobalHotkey e)
    {
        switch (e)
        {
            case EGlobalHotkey.ShowForm:
                Dispatcher.UIThread.Post(() => ShowHideWindow(null));
                break;

            case EGlobalHotkey.SystemProxyClear:
            case EGlobalHotkey.SystemProxySet:
            case EGlobalHotkey.SystemProxyUnchanged:
            case EGlobalHotkey.SystemProxyPac:
                break;
        }
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_blCloseByUser)
        {
            base.OnClosing(e);
            return;
        }

        try
        {
            Logging.SaveLog("OnClosing -> " + e.CloseReason);
            switch (e.CloseReason)
            {
                case WindowCloseReason.OwnerWindowClosing or WindowCloseReason.WindowClosing:
                    e.Cancel = true;
                    ShowHideWindow(false);
                    break;

                case WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown:
                    e.Cancel = true;
                    if (!_shutdownInProgress)
                    {
                        _shutdownInProgress = true;
                        V2FluxUiAction.Dispatch(CompleteGracefulShutdownAsync);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("OnClosing", ex);
        }

        base.OnClosing(e);
    }

    private async Task CompleteGracefulShutdownAsync()
    {
        try
        {
            V2FluxTrayMenuBuilder.ClosePopup();
            await AppManager.Instance.AppExitAsync(false);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CompleteGracefulShutdownAsync", ex);
        }
        finally
        {
            _blCloseByUser = true;
            AppManager.Instance.Shutdown(true);
        }
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is TextBox or AvaloniaEdit.Editing.TextArea)
            {
                return;
            }
            switch (e.Key)
            {
                case Key.V:
                    V2FluxUiAction.Dispatch(() => AddServerViaClipboardAsync());
                    break;
                case Key.S when Utils.IsWindows():
                    V2FluxUiAction.Dispatch(() => ScanScreenTaskAsync());
                    break;
            }
        }
        else if (e.Key == Key.F5 && ViewModel is { } viewModel)
        {
            e.Handled = true;
            V2FluxUiAction.Dispatch(() => viewModel.Reload());
        }
    }

    private void MenuSettingsSetUWP_Click(object? sender, RoutedEventArgs e)
        => ProcUtils.StartUwpLoopbackTool();

    public async Task AddServerViaClipboardAsync()
    {
        var clipboardData = await AvaUtils.GetClipboardData(this);
        if (clipboardData.IsNotEmpty() && ViewModel != null)
        {
            await ViewModel.AddServerViaClipboardAsync(clipboardData);
        }
    }

    public async Task ScanScreenTaskAsync()
    {
        ShowHideWindow(false);
        await Task.Delay(200);
        var bytes = QRCodeAvaloniaUtils.CaptureScreen();
        if (bytes != null && ViewModel != null)
        {
            await ViewModel.ScanScreenResult(bytes);
        }
        ShowHideWindow(true);
    }

    private void MenuBackupAndRestore_Click(object? sender, RoutedEventArgs e)
    {
        _backupAndRestoreView ??= new V2FluxBackupAndRestoreView();
        _backupAndRestoreView.ViewModel = ViewModel?.BackupAndRestoreViewModel;
        DialogHost.Show(_backupAndRestoreView);
    }

    private void MenuSubscriptionWorkflow_Click(object? sender, RoutedEventArgs e)
    {
        _subscriptionWorkflowView ??= new V2FluxSubscriptionWorkflowView();
        _subscriptionWorkflowView.ViewModel = ViewModel?.SubscriptionWorkflowViewModel;
        DialogHost.Show(_subscriptionWorkflowView);
    }

    private void Shutdown(bool obj)
    {
        V2FluxTrayMenuBuilder.ClosePopup();
        if (obj)
        {
            V2FluxWindowsRestartManager.Unregister();
        }
        if (obj && !_blCloseByUser) _blCloseByUser = obj;
        StorageUI();
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            HotkeyManager.Instance.Dispose();
            desktop.Shutdown();
        }
    }

    #endregion Event

    #region UI

    public void ShowHideWindow(bool? blShow)
    {
        var bl = blShow ??
                 (Utils.IsLinux() || Utils.IsMacOS()
                     ? (!AppManager.Instance.ShowInTaskbar ^ (WindowState == WindowState.Minimized))
                     : !AppManager.Instance.ShowInTaskbar);
        if (bl)
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Focus();
            _healthTimer?.Start();
            StatusBarViewModel.Instance.RefreshHealth();
            _homeView?.SetWindowVisible(true);
            _monitoringView?.SetWindowVisible(true);
            if (mainSectionHost.Content is null)
            {
                SelectNavTabCore(_activeNavIndex);
            }
        }
        else
        {
            if (Utils.IsLinux() && _config.UiItem.Hide2TrayWhenClose == false)
            {
                WindowState = WindowState.Minimized;
                _healthTimer?.Stop();
                _homeView?.SetWindowVisible(false);
                _monitoringView?.SetWindowVisible(false);
                UnloadSecondaryViewsOnTrayHide();
                TrimWorkingSetInBackground();
                return;
            }
            foreach (var ownedWindow in OwnedWindows) ownedWindow.Close();
            _healthTimer?.Stop();
            _homeView?.SetWindowVisible(false);
            _monitoringView?.SetWindowVisible(false);
            UnloadSecondaryViewsOnTrayHide();
            Hide();
            TrimWorkingSetInBackground();
        }

        AppManager.Instance.ShowInTaskbar = bl;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);

    private static int _trimInFlight;

    private static void TrimWorkingSetInBackground()
    {
        if (Interlocked.Exchange(ref _trimInFlight, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode =
                    System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                if (Utils.IsWindows())
                {
                    using var current = System.Diagnostics.Process.GetCurrentProcess();
                    SetProcessWorkingSetSize(current.Handle, -1, -1);
                }
            }
            catch
            {
                // Best-effort trim while hidden in tray.
            }
            finally
            {
                Interlocked.Exchange(ref _trimInFlight, 0);
            }
        });
    }

    protected override void OnLoaded(object? sender, RoutedEventArgs e)
    {
        base.OnLoaded(sender, e);
        if (_config.UiItem.AutoHideStartup) ShowHideWindow(false);
    }

    private void StorageUI()
    {
        var width = _isMinimalWindowMode ? _savedFullWidth : Width;
        var height = _isMinimalWindowMode ? _savedFullHeight : Height;
        ConfigTextHandler.SaveWindowSizeItem(GetType().Name, width, height);
    }

    private void RefreshTrayIcon()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop
            && desktop.MainWindow is not null)
        {
            desktop.MainWindow.Icon = AvaUtils.GetAppIcon(_config.SystemProxyItem.SysProxyType);
            var iconsList = TrayIcon.GetIcons(Application.Current);
            if (iconsList is { Count: > 0 })
            {
                iconsList[0].Icon = desktop.MainWindow.Icon;
                TrayIcon.SetIcons(Application.Current, iconsList);
            }
        }
    }

    private async Task<string?> PasswordInputAsync()
    {
        var dialog = new V2FluxSudoPasswordInputView();
        var obj = await DialogHost.Show(dialog);
        var password = obj?.ToString();
        if (password.IsNullOrEmpty())
        {
            StatusBarViewModel.Instance.EnableTun = false;
            return password;
        }
        AppManager.Instance.LinuxSudoPwd = password;
        return password;
    }

    #endregion UI

    private void MenuFullConfigTemplate_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var choiceWindow = new V2FluxConfigEditorChoiceWindow();
        var choice = await choiceWindow.ShowDialog<V2FluxConfigEditorChoice>(this);
        switch (choice)
        {
            case V2FluxConfigEditorChoice.Standard when ViewModel is not null:
                await ViewModel.FullConfigTemplateAsync();
                break;
            case V2FluxConfigEditorChoice.UserRules:
            case V2FluxConfigEditorChoice.GlobalRules:
                SelectNavTab(1);
                break;
            case V2FluxConfigEditorChoice.ViewLoadedMihomo:
                await V2FluxConfigDialogs.ShowLoadedMihomoAsync(this);
                break;
            case V2FluxConfigEditorChoice.ViewLoadedXray:
                await V2FluxConfigDialogs.ShowLoadedXrayAsync(this);
                break;
        }
    });

    private void MenuV2FluxDiagnosticLog_Click(object? sender, RoutedEventArgs e)
        => StatusBarViewModel.Instance.ExportDiagnosticLogCmd.ExecuteSafe("MainWindow.ExportDiagnosticLog");
}
