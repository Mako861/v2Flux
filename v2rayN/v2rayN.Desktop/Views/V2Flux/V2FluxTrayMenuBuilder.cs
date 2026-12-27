using Avalonia.Controls;
using Avalonia.Threading;

namespace v2rayN.Desktop.Views.V2Flux;

/// <summary>
/// Replaces the native system tray context menu with the themed v2Flux popup window
/// so both left-click and right-click open the unified Flux Orbit tray panel directly.
/// </summary>
internal static class V2FluxTrayMenuBuilder
{
    private static bool _refreshQueued;
    private static bool _menuHooked;
    private static V2FluxTrayPopupWindow? _popup;

    internal static void TogglePopup(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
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
        var icon = TrayIcon.GetIcons(app)?.FirstOrDefault();
        if (icon is not null && !_menuHooked)
        {
            // Keep an empty NativeMenu attached so right-clicking the tray icon
            // opens the themed v2Flux popup directly instead of a native OS menu.
            var hookMenu = new NativeMenu();
            hookMenu.Opening += (_, _) => Dispatcher.UIThread.Post(
                () => TogglePopup(app, onAddFromClipboard, onExit));
            icon.Menu = hookMenu;
            _menuHooked = true;
        }

        if (_popup is { IsVisible: true })
        {
            _popup.RefreshState();
        }
    }
}
