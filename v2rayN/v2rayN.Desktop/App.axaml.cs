using ServiceLib.V2Flux;
using V2Flux.Integration;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.ViewModels;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);

        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        Dispatcher.UIThread.UnhandledException += Dispatcher_UnhandledException;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var viewLocator = SimpleViewLocator.Instance;
        DataTemplates.Add(viewLocator);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (!Design.IsDesignMode)
            {
                AppManager.Instance.InitComponents();
                V2FluxLocalization.Apply(ConfigTextHandler.Config.UiItem.CurrentLanguage);
                V2FluxTheme.Apply(ConfigTextHandler.Config.UiItem.CurrentTheme);
                V2FluxTextBoxClearHelper.Install();
                V2FluxGridUtils.InstallNonOverlappingScrollBars();
                V2FluxHost.Current = new V2FluxHostImpl(ui: new DesktopV2FluxUiHost());
                _ = V2FluxHost.Guard.RecoverEgressGuardAsync();
                _ = Task.Run(() => ServiceLib.V2Flux.Application.LocalGuiArchiveUpdate.CleanupUpdateArchives(Utils.GetTempPath()));
                DataContext = StatusBarViewModel.Instance;
            }

            if (!Design.IsDesignMode && (ConfigTextHandler.Config.UiItem.CurrentLanguage.IsNullOrEmpty()
                || ConfigTextHandler.Config.V2FluxItem?.HardKillSwitchIntroShown != true
                || ConfigTextHandler.Config.V2FluxItem?.OnboardingShown != true))
            {
                var setup = new FirstRunLanguageWindow();
                desktop.MainWindow = setup;
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                setup.Closed += (_, _) =>
                {
                    if (!setup.Completed)
                    {
                        desktop.Shutdown();
                        return;
                    }
                    RefreshTrayMenu();
                    CreateMainWindow(viewLocator, desktop, setup.AddedSubscriptionId);
                    desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
                };
            }
            else
            {
                CreateMainWindow(viewLocator, desktop);
                desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
            }
            if (!Design.IsDesignMode)
            {
                RefreshTrayMenu();
            }

            if (OperatingSystem.IsMacOS())
            {
                Current?.TryGetFeature<IActivatableLifetime>()?.Activated += OnMacOSActivated;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    // v2Flux: delegate dynamic system tray menu building to V2FluxTrayMenuBuilder.
    internal void RefreshTrayMenu()
        => Views.V2Flux.V2FluxTrayMenuBuilder.Refresh(this, MenuAddServerViaClipboardClick, MenuExit_Click);

    internal void RequestTrayMenuRefresh()
        => Views.V2Flux.V2FluxTrayMenuBuilder.RequestRefresh(this, MenuAddServerViaClipboardClick, MenuExit_Click);

    private void TrayIcon_Clicked(object? sender, EventArgs e)
    {
        if (OperatingSystem.IsMacOS())
        {
            Views.V2Flux.V2FluxTrayMenuBuilder.TogglePopup(this, MenuAddServerViaClipboardClick, MenuExit_Click);
            return;
        }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow mainWindow })
        {
            var shouldShow = !(mainWindow.IsVisible && mainWindow.WindowState != WindowState.Minimized);
            if (shouldShow)
            {
                Views.V2Flux.V2FluxTrayMenuBuilder.ClosePopup();
            }
            mainWindow.ShowHideWindow(shouldShow);
        }
    }

    private static void CreateMainWindow(SimpleViewLocator viewLocator, IClassicDesktopStyleApplicationLifetime desktop, string? autoUpdateSubId = null)
    {
        var mainWindowViewModel = new MainWindowViewModel();
        var mainWindow = (MainWindow)viewLocator.Build(mainWindowViewModel);
        mainWindow.ViewModel = mainWindowViewModel;
        desktop.MainWindow = mainWindow;
        mainWindow.Show();
        if (!string.IsNullOrWhiteSpace(autoUpdateSubId))
        {
            Dispatcher.UIThread.Post(() => _ = mainWindowViewModel.UpdateSubscriptionProcess(autoUpdateSubId, false), DispatcherPriority.Background);
        }
    }

    #region MacOS Activation

    private void OnMacOSActivated(object? sender, ActivatedEventArgs args)
    {
        if (args.Kind != ActivationKind.Reopen)
        {
            return;
        }

        if ((ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is not MainWindow mainWindow)
        {
            return;
        }

        var isMiniaturized = MacAppUtils.IsWindowMiniaturized(mainWindow);

        Dispatcher.UIThread.Post(() =>
        {
            if (isMiniaturized)
            {
                RestoreMacOSAccessoryPolicyAfterMiniaturize(mainWindow);
                mainWindow.ShowHideWindow(true);
                return;
            }

            if (!ConfigTextHandler.Config.UiItem.MacOSShowInDock)
            {
                MacAppUtils.SetActivationPolicyAccessory();
            }

            mainWindow.ShowHideWindow(true);
        });
    }

    private static void RestoreMacOSAccessoryPolicyAfterMiniaturize(MainWindow mainWindow)
    {
        if (ConfigTextHandler.Config.UiItem.MacOSShowInDock)
        {
            return;
        }

        mainWindow
            .GetObservable(Window.WindowStateProperty)
            .Skip(1)
            .Where(state => state != WindowState.Minimized)
            .Take(1)
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .Subscribe(_ => QueueMacOSAccessoryPolicyRestore(mainWindow));
    }

    private static void QueueMacOSAccessoryPolicyRestore(MainWindow mainWindow)
    {
        // AppKit may keep isMiniaturized set until the Dock restore animation finishes.
        DispatcherTimer.RunOnce(() => RestoreMacOSAccessoryPolicy(mainWindow), TimeSpan.FromMilliseconds(300));
    }

    private static void RestoreMacOSAccessoryPolicy(MainWindow mainWindow)
    {
        if (ConfigTextHandler.Config.UiItem.MacOSShowInDock || MacAppUtils.IsWindowMiniaturized(mainWindow))
        {
            return;
        }

        MacAppUtils.SetActivationPolicyAccessory();
        mainWindow.Activate();
        mainWindow.Focus();
    }

    #endregion MacOS Activation

    #region App Event

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject != null)
        {
            Logging.SaveLog("CurrentDomain_UnhandledException", (Exception)e.ExceptionObject);
        }
    }

    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Logging.SaveLog("TaskScheduler_UnobservedTaskException", e.Exception);
    }

    private Type? _lastDispatcherExceptionType;
    private DateTimeOffset _lastDispatcherExceptionWindowStart = DateTimeOffset.MinValue;
    private int _lastDispatcherExceptionCount;

    private void Dispatcher_UnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // An unhandled exception escaping a dispatcher operation on the UI thread
        // terminates the process (SIGABRT on macOS). This is observed when the Mac
        // sleeps/wakes: shutdown- and startup-time callbacks throw while the app is
        // already closing or not fully initialized. Log and keep the process alive,
        // unless the exact same exception is looping rapidly in a broken render pass.
        try
        {
            Logging.SaveLog("Dispatcher_UnhandledException", e.Exception);
        }
        catch
        {
            // Ignore logging failures
        }

        var now = DateTimeOffset.UtcNow;
        var exType = e.Exception.GetType();
        if (exType == _lastDispatcherExceptionType && (now - _lastDispatcherExceptionWindowStart) < TimeSpan.FromSeconds(2))
        {
            _lastDispatcherExceptionCount++;
        }
        else
        {
            _lastDispatcherExceptionType = exType;
            _lastDispatcherExceptionWindowStart = now;
            _lastDispatcherExceptionCount = 1;
        }

        e.Handled = _lastDispatcherExceptionCount <= 20;
    }

    private async void MenuAddServerViaClipboardClick(object? sender, EventArgs e)
    {
        try
        {
            if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: not null })
            {
                AppEvents.AddServerViaClipboardRequested.Publish();
                await Task.Delay(1000);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("MenuAddServerViaClipboardClick", ex);
        }
    }

    private async void MenuExit_Click(object? sender, EventArgs e)
    {
        try
        {
            Views.V2Flux.V2FluxTrayMenuBuilder.ClosePopup();
            if (V2FluxHost.Guard.IsHardKillSwitchArmed)
            {
                NoticeManager.Instance.SendMessageEx(v2rayN.Desktop.Common.V2FluxLocalization.Get("V2F_KillExiting"));
                await V2FluxHost.Guard.OnAppClosingAsync();
            }
            await AppManager.Instance.AppExitAsync(false);
            AppManager.Instance.Shutdown(true);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("MenuExit_Click", ex);
        }
    }

    #endregion App Event

    private sealed class DesktopV2FluxUiHost : IV2FluxUiHost
    {
        public async Task<SubscriptionMode?> AskSubscriptionModeAsync(IReadOnlyList<string> urls)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                var viewModel = new SubscriptionModeViewModel(urls);
                var ok = await AppManager.Instance.WindowDialog.ShowDialogAsync(viewModel);
                return ok == true ? viewModel.SelectedMode : null;
            }
            var tcs = new TaskCompletionSource<SubscriptionMode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var viewModel = new SubscriptionModeViewModel(urls);
                    var ok = await AppManager.Instance.WindowDialog.ShowDialogAsync(viewModel);
                    tcs.TrySetResult(ok == true ? viewModel.SelectedMode : null);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return await tcs.Task;
        }

        public async Task ShowErrorAsync(string message)
        {
            // Critical failures may originate from a background load;
            // show the modal dialog on the UI thread and await its close.
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await UI.ShowInfo(message);
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            await tcs.Task;
        }
    }
}
