using Avalonia.Controls;
using Avalonia.Threading;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Views.V2Flux;

/// <summary>
/// Builds and refreshes the dynamic v2Flux system tray menu outside upstream App.axaml.cs.
/// </summary>
internal static class V2FluxTrayMenuBuilder
{
    private static bool _refreshQueued;
    private static V2FluxTrayPopupWindow? _popup;

    internal static void TogglePopup(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        if (_popup is { IsVisible: true })
        {
            _popup.Hide();
            return;
        }
        _popup ??= new V2FluxTrayPopupWindow(app, onAddFromClipboard, onExit);
        _popup.ShowNearTray();
    }

    internal static void RequestRefresh(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        DispatcherTimer.RunOnce(() =>
        {
            _refreshQueued = false;
            Refresh(app, onAddFromClipboard, onExit);
        }, TimeSpan.FromMilliseconds(150));
    }

    internal static void Refresh(Application app, EventHandler onAddFromClipboard, EventHandler onExit)
    {
        var icons = TrayIcon.GetIcons(app);
        var menu = icons?.FirstOrDefault()?.Menu;
        if (menu is null)
        {
            return;
        }

        var status = StatusBarViewModel.Instance;
        var isRu = Thread.CurrentThread.CurrentUICulture.TwoLetterISOLanguageName == "ru";
        var mainVm = (app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow is MainWindow mw
            ? mw.ViewModel
            : null;
        var pvm = mainVm?.ProfilesViewModel;
        var config = ConfigTextHandler.Config;

        if (_popup is { IsVisible: true })
        {
            _popup.RefreshState();
        }

        menu.Items.Clear();

        // 0. Open themed Flux Orbit tray popup
        var openPanelItem = new NativeMenuItem(isRu ? "Панель трея v2Flux" : "v2Flux Tray Panel");
        openPanelItem.Click += (_, _) => TogglePopup(app, onAddFromClipboard, onExit);
        menu.Items.Add(openPanelItem);
        menu.Items.Add(new NativeMenuItemSeparator());

        // 1. Live status header
        string statusText;
        if (V2FluxHost.Guard.IsHardKillSwitchArmed)
        {
            statusText = isRu ? "⛔ Заблокировано Kill Switch" : "⛔ Blocked by Kill Switch";
        }
        else if (status.EnableTun)
        {
            var active = pvm?.ProfileItems.FirstOrDefault(p => p.IsActive);
            var activeName = active is not null
                ? V2FluxDisplayHelpers.StripLeadingFlag(active.Remarks)
                : V2FluxDisplayHelpers.StripLeadingFlag(status.RunningServerDisplay);
            if (string.IsNullOrWhiteSpace(activeName) || activeName == "-")
            {
                statusText = isRu ? "● VPN включён" : "● VPN ON";
            }
            else
            {
                statusText = isRu ? $"● VPN включён · {activeName}" : $"● VPN ON · {activeName}";
            }
        }
        else
        {
            statusText = isRu ? "○ VPN выключен" : "○ VPN OFF";
        }
        menu.Items.Add(new NativeMenuItem(statusText) { IsEnabled = false });

        // 2. VPN (TUN) toggle
        var tunItem = new NativeMenuItem("VPN (TUN)")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = status.EnableTun,
        };
        tunItem.Click += (_, _) =>
        {
            status.EnableTun = !status.EnableTun;
            RequestRefresh(app, onAddFromClipboard, onExit);
        };
        menu.Items.Add(tunItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        // 3. Subscription switcher submenu
        if (pvm is not null && pvm.SubItems.Count > 0)
        {
            var subMenu = new NativeMenu();
            foreach (var sub in pvm.SubItems)
            {
                var label = string.IsNullOrEmpty(sub.Id)
                    ? (isRu ? "Все подписки" : "All subscriptions")
                    : (string.IsNullOrWhiteSpace(sub.Remarks) ? sub.Id : sub.Remarks);
                var subEntry = new NativeMenuItem(label)
                {
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = string.Equals(config.SubIndexId ?? string.Empty, sub.Id ?? string.Empty, StringComparison.Ordinal),
                };
                var capturedSub = sub;
                subEntry.Click += (_, _) =>
                {
                    pvm.SelectedSub = capturedSub;
                    RequestRefresh(app, onAddFromClipboard, onExit);
                };
                subMenu.Items.Add(subEntry);
            }
            var currentSub = pvm.SubItems.FirstOrDefault(s =>
                string.Equals(config.SubIndexId ?? string.Empty, s.Id ?? string.Empty, StringComparison.Ordinal));
            var currentSubLabel = currentSub is null || string.IsNullOrEmpty(currentSub.Id)
                ? (isRu ? "Все" : "All")
                : (string.IsNullOrWhiteSpace(currentSub.Remarks) ? currentSub.Id : currentSub.Remarks);
            menu.Items.Add(new NativeMenuItem(isRu ? $"Подписка: {currentSubLabel}" : $"Subscription: {currentSubLabel}") { Menu = subMenu });
        }

        // 4. Configuration switcher submenu (capped at 40, always keeping active profile)
        if (pvm is not null && pvm.ProfileItems.Count > 0)
        {
            var srvMenu = new NativeMenu();
            var list = pvm.ProfileItems.Take(40).ToList();
            var active = pvm.ProfileItems.FirstOrDefault(p => p.IsActive);
            if (active is not null && list.All(p => p.IndexId != active.IndexId))
            {
                list.Insert(0, active);
            }
            foreach (var profile in list)
            {
                var name = V2FluxDisplayHelpers.StripLeadingFlag(profile.Remarks);
                if (string.IsNullOrWhiteSpace(name)) name = profile.Address ?? "Профиль";
                if (profile.Delay > 0) name = $"{name} ({profile.Delay} мс)";
                var srvEntry = new NativeMenuItem(name)
                {
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = profile.IsActive,
                };
                var id = profile.IndexId;
                srvEntry.Click += async (_, _) =>
                {
                    await pvm.SetDefaultServer(id);
                    RequestRefresh(app, onAddFromClipboard, onExit);
                };
                srvMenu.Items.Add(srvEntry);
            }
            var activeSrvLabel = active is not null
                ? V2FluxDisplayHelpers.StripLeadingFlag(active.Remarks)
                : (isRu ? "не выбрана" : "none");
            if (string.IsNullOrWhiteSpace(activeSrvLabel)) activeSrvLabel = active?.Address ?? "—";
            menu.Items.Add(new NativeMenuItem(isRu ? $"Конфигурация: {activeSrvLabel}" : $"Configuration: {activeSrvLabel}") { Menu = srvMenu });
        }

        // 5. Routing mode submenu (v2Flux Rules / Global)
        if (status.IsV2FluxRoutingMode)
        {
            var routeMenu = new NativeMenu();
            var isGlobal = status.IsV2FluxGlobalMode;

            var rulesItem = new NativeMenuItem("Rules")
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = !isGlobal,
            };
            rulesItem.Click += async (_, _) =>
            {
                await status.SetV2FluxRoutingModeAsync("rule");
                RequestRefresh(app, onAddFromClipboard, onExit);
            };

            var globalItem = new NativeMenuItem("Global")
            {
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = isGlobal,
            };
            globalItem.Click += async (_, _) =>
            {
                await status.SetV2FluxRoutingModeAsync("global");
                RequestRefresh(app, onAddFromClipboard, onExit);
            };

            routeMenu.Items.Add(rulesItem);
            routeMenu.Items.Add(globalItem);
            var modeLabel = isGlobal ? "Global" : "Rules";
            menu.Items.Add(new NativeMenuItem(isRu ? $"Режим: {modeLabel}" : $"Mode: {modeLabel}") { Menu = routeMenu });
        }

        // 6. Kill Switch toggle
        var ksItem = new NativeMenuItem("Kill Switch")
        {
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = status.KillSwitchOn,
            Command = status.ToggleKillSwitchCmd,
        };
        menu.Items.Add(ksItem);

        menu.Items.Add(new NativeMenuItemSeparator());

        // 7. Quick actions
        menu.Items.Add(new NativeMenuItem(ResUI.menuSubUpdate) { Command = status.SubUpdateCmd });
        var clipItem = new NativeMenuItem(ResUI.menuAddServerViaClipboard);
        clipItem.Click += onAddFromClipboard;
        menu.Items.Add(clipItem);
        menu.Items.Add(new NativeMenuItem(isRu ? "Собрать диагностический лог" : "Collect diagnostic log") { Command = status.ExportDiagnosticLogCmd });

        menu.Items.Add(new NativeMenuItemSeparator());

        // 8. Window & Exit
        menu.Items.Add(new NativeMenuItem(ResUI.menuShowOrHideMainWindow) { Command = status.NotifyLeftClickCmd });
        var exitItem = new NativeMenuItem(ResUI.menuExit);
        exitItem.Click += onExit;
        menu.Items.Add(exitItem);
    }
}
