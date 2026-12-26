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

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private static Config _config = null!;
    private readonly WindowNotificationManager? _manager;
    private CheckUpdateView? _checkUpdateView;
    private V2FluxBackupAndRestoreView? _backupAndRestoreView;
    private V2FluxSubscriptionWorkflowView? _subscriptionWorkflowView;
    private bool _blCloseByUser;

    private V2FluxMsgView? _msgView;
    private ClashConnectionsView? _clashConnectionsView;
    private V2FluxClashProxiesView? _clashProxiesView;

    private V2FluxHomeView? _homeView;
    private V2FluxRulesView? _rulesView;
    private V2FluxMonitoringView? _monitoringView;
    private V2FluxSettingsView? _settingsView;
    private V2FluxHelpView? _helpView;

    private int _activeNavIndex;

    public MainWindow()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;
        _manager = new WindowNotificationManager(TopLevel.GetTopLevel(this))
        {
            MaxItems = 3,
            Position = NotificationPosition.TopRight
        };

        txtAppVersion.Text = Utils.GetDisplayVersion();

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
            ViewModel.ProfilesViewModel.SubItems.CollectionChanged += onTrayCollectionChanged;
            ViewModel.ProfilesViewModel.ProfileItems.CollectionChanged += onTrayCollectionChanged;
            new ActionDisposable(() =>
            {
                if (ViewModel is null) return;
                ViewModel.ProfilesViewModel.SubItems.CollectionChanged -= onTrayCollectionChanged;
                ViewModel.ProfilesViewModel.ProfileItems.CollectionChanged -= onTrayCollectionChanged;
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
            healthTimer.Start();
            new TimerStopDisposable(healthTimer).DisposeWith(disposables);
            status.RefreshHealth();

            // PasswordInputInteraction is registered above; only now can we ask
            // for UAC/sudo without silently failing the TUN start.
            status.MarkTunPreflightReady();

            AppEvents.SendSnackMsgRequested
                .AsObservable()
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(async content => await DelegateSnackMsg(content))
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

    private void InitThemeMenu()
    {
        var items = new (Button Item, string Key, string BaseLabel)[]
        {
            (miThemeOrbitDark, nameof(ETheme.V2Flux), "◐ Flux Orbit (базовая)"),
            (miThemeOrbitLight, nameof(ETheme.V2FluxLight), "☀ Flux Orbit Светлая"),
            (miThemeGrayDark, nameof(ETheme.SimpleGrayDark), "▪ Simple Gray (Тёмная)"),
            (miThemeGrayLight, nameof(ETheme.SimpleGrayLight), "▫ Simple Gray (Светлая)"),
            (miThemeMidnight, nameof(ETheme.Midnight), "● Midnight (Синяя)"),
            (miThemeGraphite, nameof(ETheme.Graphite), "◆ Graphite (Графит)"),
        };

        void UpdateMarks()
        {
            var current = ThemeMigration.Normalize(_config.UiItem.CurrentTheme) ?? nameof(ETheme.V2Flux);
            foreach (var (item, key, baseLabel) in items)
            {
                var isActive = string.Equals(current, key, StringComparison.Ordinal);
                item.Content = isActive ? $"✓ {baseLabel}" : baseLabel;
                item.Classes.Set("active", isActive);
            }
        }

        foreach (var (item, key, _) in items)
        {
            item.Click += async (_, _) =>
            {
                _config.UiItem.CurrentTheme = key;
                V2FluxTheme.Apply(key);
                UpdateMarks();
                btnThemeMenu.Flyout?.Hide();
                await ConfigTextHandler.SaveConfig();
            };
        }

        var fontItems = new (Button Item, int Size)[]
        {
            (miFontSmaller, 13),
            (miFontDefault, 0),
            (miFontLarger, 16),
        };

        void ApplyFontSize(int size)
        {
            FontSize = size > 0 ? size : 14.5;
            foreach (var (item, itemSize) in fontItems)
            {
                item.Classes.Set("active", itemSize == size);
            }
        }

        foreach (var (item, size) in fontItems)
        {
            item.Click += async (_, _) =>
            {
                _config.UiItem.CurrentFontSize = size;
                ApplyFontSize(size);
                await ConfigTextHandler.SaveConfig();
            };
        }

        UpdateMarks();
        ApplyFontSize(_config.UiItem.CurrentFontSize);
    }

    private void InitWindowChrome()
    {
        btnWinMinimize.Click += (_, _) => WindowState = WindowState.Minimized;
        btnWinMaximize.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        btnWinClose.Click += (_, _) => Close();

        titleBarHost.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.Source is Control src)
            {
                var cur = src as Visual;
                while (cur is not null && !ReferenceEquals(cur, titleBarHost))
                {
                    if (cur is Button or TextBox or ComboBox or MenuItem) return;
                    cur = cur.GetVisualParent();
                }
            }
            if (e.ClickCount == 2)
            {
                WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            }
            else
            {
                BeginMoveDrag(e);
            }
        };

        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
            {
                var isMax = WindowState == WindowState.Maximized;
                btnWinMaximize.Content = isMax ? "❐" : "☐";
                btnWinMaximize.SetValue(ToolTip.TipProperty, isMax ? "Восстановить" : "Развернуть");
                windowChromeBorder.BorderThickness = isMax ? new Thickness(0) : new Thickness(1);
                windowChromeBorder.Padding = isMax ? OffScreenMargin : new Thickness(0);
            }
        };
    }

    private void InitV2FluxMenu()
    {
        miV2FluxDisarmKs.Click += async (_, _) =>
        {
            try
            {
                var result = await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
                NoticeManager.Instance.Enqueue(result.Success
                    ? "Kill Switch снят или не был активен."
                    : $"Не удалось снять Kill Switch: {result.Msg}");
            }
            catch (Exception ex)
            {
                NoticeManager.Instance.Enqueue($"Не удалось снять Kill Switch: {ex.Message}");
            }
            finally
            {
                StatusBarViewModel.Instance.RefreshKillSwitchStatus();
                StatusBarViewModel.Instance.RefreshHealth();
            }
        };
        miV2FluxDiagLog.Click += MenuV2FluxDiagnosticLog_Click;
        miV2FluxShowMihomo.Click += async (_, _) => await V2FluxConfigDialogs.ShowLoadedMihomoAsync(this);
        miV2FluxShowXray.Click += async (_, _) => await V2FluxConfigDialogs.ShowLoadedXrayAsync(this);
        miV2FluxConfigEditor.Click += MenuFullConfigTemplate_Click;
        miV2FluxExit.Click += async (_, _) =>
        {
            if (V2FluxHost.Guard.IsHardKillSwitchArmed)
            {
                NoticeManager.Instance.SendMessageEx("Kill Switch снимается. После закрытия v2Flux трафик пойдёт через сеть пользователя.");
                await V2FluxHost.Guard.OnAppClosingAsync();
            }
            await AppManager.Instance.AppExitAsync(false);
            AppManager.Instance.Shutdown(true);
        };
    }

    private void EnsureChildViews()
    {
        if (ViewModel is null)
        {
            return;
        }

        _msgView ??= new V2FluxMsgView { DataContext = ViewModel.MsgViewModel };
        _clashProxiesView ??= new V2FluxClashProxiesView { DataContext = ViewModel.ClashProxiesViewModel };
        _clashConnectionsView ??= new ClashConnectionsView { DataContext = ViewModel.ClashConnectionsViewModel };
        _checkUpdateView ??= new CheckUpdateView { ViewModel = ViewModel.CheckUpdateViewModel };

        if (_monitoringView is null)
        {
            _monitoringView = new V2FluxMonitoringView();
            _monitoringView.AttachViews(_msgView, _clashConnectionsView, _clashProxiesView, ViewModel.ClashConnectionsViewModel);
            _monitoringView.ExportDiagLogRequested += () => MenuV2FluxDiagnosticLog_Click(null, new RoutedEventArgs());
        }

        if (_homeView is null)
        {
            _homeView = new V2FluxHomeView { DataContext = ViewModel };
            _homeView.NavigateToRulesRequested += () => SelectNavTab(1);
            _homeView.NavigateToMonitorRequested += subTab =>
            {
                SelectNavTab(2);
                _monitoringView?.SelectTab(subTab);
            };
            _homeView.NavigateToSettingsSubsRequested += () =>
            {
                SelectNavTab(3);
                _settingsView?.SelectCategory(0);
            };
            _homeView.OpenSubscriptionWorkflowRequested += () => MenuSubscriptionWorkflow_Click(null, new RoutedEventArgs());
        }

        if (_helpView is null)
        {
            _helpView = new V2FluxHelpView();
            _helpView.NavigateHomeRequested += () => SelectNavTab(0);
            _helpView.NavigateRulesRequested += () => SelectNavTab(1);
            _helpView.NavigateSettingsRequested += cat =>
            {
                SelectNavTab(3);
                _settingsView?.SelectCategory(cat);
            };
            _helpView.NavigateUpdatesRequested += () => SelectNavTab(5);
            _helpView.ExportDiagLogRequested += () => MenuV2FluxDiagnosticLog_Click(null, new RoutedEventArgs());
            _helpView.RunVpnDiagnosticsRequested += () => MenuV2FluxVpnDiagnostics_Click(null, new RoutedEventArgs());
        }
    }

    private void SelectNavTab(int index)
    {
        _activeNavIndex = index;

        btnNavHome.Classes.Set("active", index == 0);
        btnNavRules.Classes.Set("active", index == 1);
        btnNavMonitoring.Classes.Set("active", index == 2);
        btnNavSettings.Classes.Set("active", index == 3);
        btnNavHelp.Classes.Set("active", index == 4);
        btnNavUpdates.Classes.Set("active", index == 5);

        EnsureChildViews();

        switch (index)
        {
            case 1:
                mainSectionHost.Content = _rulesView ??= new V2FluxRulesView { DataContext = ViewModel };
                break;
            case 2:
                mainSectionHost.Content = _monitoringView;
                break;
            case 3:
                mainSectionHost.Content = _settingsView ??= CreateSettingsView();
                break;
            case 4:
                mainSectionHost.Content = _helpView;
                break;
            case 5:
                AppEvents.HasUpdateNotified.Publish(false);
                mainSectionHost.Content = _checkUpdateView;
                break;
            default:
                mainSectionHost.Content = _homeView;
                break;
        }
    }

    private V2FluxSettingsView CreateSettingsView()
    {
        var view = new V2FluxSettingsView { DataContext = ViewModel };
        view.OpenBackupAndRestoreRequested += () => MenuBackupAndRestore_Click(null, new RoutedEventArgs());
        view.OpenSubscriptionWorkflowRequested += () => MenuSubscriptionWorkflow_Click(null, new RoutedEventArgs());
        view.OpenUwpLoopbackRequested += () => MenuSettingsSetUWP_Click(null, new RoutedEventArgs());
        view.OpenFullConfigTemplateRequested += () => MenuFullConfigTemplate_Click(null, new RoutedEventArgs());
        view.NavigateUpdatesRequested += () => SelectNavTab(5);
        view.RunVpnDiagnosticsRequested += () => MenuV2FluxVpnDiagnostics_Click(null, new RoutedEventArgs());
        view.TrafficVisibilityChanged += () => _homeView?.ReloadTrafficVisibility();
        return view;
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

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        if (_blCloseByUser) return;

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
                    await AppManager.Instance.AppExitAsync(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("OnClosing", ex);
        }

        base.OnClosing(e);
    }

    private async void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            switch (e.Key)
            {
                case Key.V:
                    await AddServerViaClipboardAsync();
                    break;
                case Key.S:
                    await ScanScreenTaskAsync();
                    break;
            }
        }
        else if (e.Key == Key.F5 && ViewModel is { } viewModel)
        {
            e.Handled = true;
            await viewModel.Reload();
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
        }
        else
        {
            if (Utils.IsLinux() && _config.UiItem.Hide2TrayWhenClose == false)
            {
                WindowState = WindowState.Minimized;
                return;
            }
            foreach (var ownedWindow in OwnedWindows) ownedWindow.Close();
            Hide();
        }

        AppManager.Instance.ShowInTaskbar = bl;
    }

    protected override void OnLoaded(object? sender, RoutedEventArgs e)
    {
        base.OnLoaded(sender, e);
        if (_config.UiItem.AutoHideStartup) ShowHideWindow(false);
    }

    private void StorageUI()
        => ConfigTextHandler.SaveWindowSizeItem(GetType().Name, Width, Height);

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

    private async void MenuFullConfigTemplate_Click(object? sender, RoutedEventArgs e)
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
    }

    private void MenuV2FluxDiagnosticLog_Click(object? sender, RoutedEventArgs e)
        => _ = StatusBarViewModel.Instance.ExportDiagnosticLogCmd.Execute().Subscribe(_ => { });

    private async void MenuV2FluxVpnDiagnostics_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            await VpnDiagnosticsRunner.RunAsync();
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"VpnDiagnostics: {ex.GetType().Name}");
            NoticeManager.Instance.SendMessageEx("Ошибка запуска диагностики VPN.");
        }
    }
}
