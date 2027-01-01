#nullable enable
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace v2rayN.Desktop.Views.V2Flux;

/// <summary>
/// Replaces the native system tray context menu with the themed v2Flux popup window
/// so both left-click and right-click open the unified Flux Orbit tray panel directly.
/// </summary>
internal static class V2FluxTrayMenuBuilder
{
    private const string AvaloniaTrayPopupPrefix = "AvaloniaTrayPopupRoot_";

    private static bool _refreshQueued;
    private static TrayIcon? _hookedIcon;
    private static bool _windowHookRegistered;
    private static DateTimeOffset _lastMenuTriggerUtc = DateTimeOffset.MinValue;
    private static V2FluxTrayPopupWindow? _popup;
    private static Application? _app;
    private static EventHandler? _onAddFromClipboard;
    private static EventHandler? _onExit;
    private static Action? _testInterceptCallback;

    internal static void TogglePopup(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        RememberWiring(app, onAddFromClipboard, onExit);
        EnsureWindowInterceptHook();

        if (_popup is { IsVisible: true })
        {
            _popup.Hide();
            return;
        }
        if (_popup is not null && _popup.WasHiddenByDeactivateWithin(TimeSpan.FromMilliseconds(350)))
        {
            return;
        }
        _popup ??= new V2FluxTrayPopupWindow(app, onAddFromClipboard, onExit);
        _popup.ShowNearTray();
    }

    internal static void EnsureWindowInterceptHook()
    {
        if (_windowHookRegistered)
        {
            return;
        }
        Window.WindowOpenedEvent.AddClassHandler<Window>(OnAnyWindowOpened);
        _windowHookRegistered = true;
    }

    internal static bool IsAvaloniaTrayPopupRoot(Window window)
        => (window.Name?.StartsWith(AvaloniaTrayPopupPrefix, StringComparison.Ordinal) == true)
            || string.Equals(window.GetType().Name, "TrayPopupRoot", StringComparison.Ordinal);

    internal static IDisposable SetInterceptOverrideForTest(Action callback)
    {
        var previous = _testInterceptCallback;
        _testInterceptCallback = callback;
        return new CallbackScope(() => _testInterceptCallback = previous);
    }

    private static void RememberWiring(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        _app = app;
        _onAddFromClipboard = onAddFromClipboard;
        _onExit = onExit;
    }

    private static void OnAnyWindowOpened(Window window, RoutedEventArgs e)
    {
        if (!IsAvaloniaTrayPopupRoot(window))
        {
            return;
        }

        // Prevent Avalonia Win32's empty TrayPopupRoot dot from flashing or staying on screen.
        window.Opacity = 0;
        window.Hide();

        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                window.Close();
            }
            catch
            {
                // Ignore if already closed.
            }

            if (_testInterceptCallback is { } testCallback)
            {
                testCallback();
                return;
            }

            if (_app is not null && _onAddFromClipboard is not null && _onExit is not null)
            {
                TriggerPopupFromMenu(_app, _onAddFromClipboard, _onExit);
            }
        }, DispatcherPriority.Send);
    }

    private static void TriggerPopupFromMenu(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - _lastMenuTriggerUtc) < TimeSpan.FromMilliseconds(150))
        {
            return;
        }
        _lastMenuTriggerUtc = now;
        Dispatcher.UIThread.Post(() => TogglePopup(app, onAddFromClipboard, onExit));
    }

    internal static void ClosePopup()
    {
        if (_popup is null)
        {
            return;
        }
        _popup.ForceClose();
        _popup = null;
    }

    internal static void RequestRefresh(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        RememberWiring(app, onAddFromClipboard, onExit);
        if (_refreshQueued)
        {
            return;
        }
        _refreshQueued = true;
        DispatcherTimer.RunOnce(() =>
        {
            _refreshQueued = false;
            Refresh(app, onAddFromClipboard, onExit);
        }, TimeSpan.FromMilliseconds(150));
    }

    internal static void Refresh(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        RememberWiring(app, onAddFromClipboard, onExit);
        EnsureWindowInterceptHook();

        var icon = TrayIcon.GetIcons(app)?.FirstOrDefault();
        if (icon is not null && !ReferenceEquals(_hookedIcon, icon))
        {
            if (OperatingSystem.IsMacOS())
            {
                // A hidden NativeMenu intercepts NSStatusItem clicks on macOS;
                // App.axaml already handles Clicked.
                icon.Menu = null;
            }
            else
            {
                // Keep a placeholder item so Avalonia Win32 enters OnRightClicked()
                // and opens TrayPopupRoot (which OnAnyWindowOpened immediately closes
                // and replaces with V2FluxTrayPopupWindow). On Linux, Opening and
                // NeedsUpdate continue to trigger the same popup directly.
                var hookMenu = new NativeMenu();
                hookMenu.Add(new NativeMenuItem { Header = "v2Flux", IsVisible = false });
                hookMenu.NeedsUpdate += (_, _) => TriggerPopupFromMenu(app, onAddFromClipboard, onExit);
                hookMenu.Opening += (_, _) => TriggerPopupFromMenu(app, onAddFromClipboard, onExit);
                icon.Menu = hookMenu;
            }
            _hookedIcon = icon;
        }

        if (_popup is { IsVisible: true })
        {
            _popup.RefreshState();
        }
    }

    private sealed class CallbackScope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}
