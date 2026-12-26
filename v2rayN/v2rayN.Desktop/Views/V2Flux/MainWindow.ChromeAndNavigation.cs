using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ServiceLib.Enums;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;

namespace v2rayN.Desktop.Views;

public partial class MainWindow
{
    private void InitThemeMenu()
    {
        var items = new (Button Item, string Key, string BaseLabel)[]
        {
            (miThemeOrbitDark, nameof(ETheme.V2Flux), "V2F_S402"),
            (miThemeOrbitLight, nameof(ETheme.V2FluxLight), "V2F_S403"),
            (miThemeGrayDark, nameof(ETheme.SimpleGrayDark), "V2F_S404"),
            (miThemeGrayLight, nameof(ETheme.SimpleGrayLight), "V2F_S405"),
            (miThemeMidnight, nameof(ETheme.Midnight), "V2F_S406"),
            (miThemeGraphite, nameof(ETheme.Graphite), "V2F_S407"),
        };

        void UpdateMarks()
        {
            var current = ThemeMigration.Normalize(_config.UiItem.CurrentTheme) ?? nameof(ETheme.V2Flux);
            foreach (var (item, key, labelKey) in items)
            {
                var baseLabel = Loc.Get(labelKey);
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

        void ApplyFontSize(int size)
        {
            var clamped = size > 0 ? Math.Clamp(size, 10, 24) : 0;
            FontSize = clamped > 0 ? clamped : 14.5;
            miFontDefault.Content = clamped > 0 ? $"{clamped} px" : Loc.Get("V2F_S409");
            miFontDefault.Classes.Set("active", clamped == 0);
            miFontSmaller.IsEnabled = clamped == 0 || clamped > 10;
            miFontLarger.IsEnabled = clamped == 0 || clamped < 24;
        }

        async Task SetFontSizeAsync(int size)
        {
            var clamped = size > 0 ? Math.Clamp(size, 10, 24) : 0;
            _config.UiItem.CurrentFontSize = clamped;
            ApplyFontSize(clamped);
            await ConfigTextHandler.SaveConfig();
        }

        miFontSmaller.Click += async (_, _) =>
        {
            var baseSize = _config.UiItem.CurrentFontSize > 0 ? _config.UiItem.CurrentFontSize : 14;
            await SetFontSizeAsync(Math.Max(10, baseSize - 1));
        };
        miFontLarger.Click += async (_, _) =>
        {
            var baseSize = _config.UiItem.CurrentFontSize > 0 ? _config.UiItem.CurrentFontSize : 14;
            await SetFontSizeAsync(Math.Min(24, baseSize + 1));
        };
        miFontDefault.Click += async (_, _) => await SetFontSizeAsync(0);

        Loc.Watch(this, () =>
        {
            UpdateMarks();
            ApplyFontSize(_config.UiItem.CurrentFontSize);
        });
        UpdateMarks();
        ApplyFontSize(_config.UiItem.CurrentFontSize);
        ApplyFontFamily(_config.UiItem.CurrentFontFamily);
    }

    private void ApplyFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family))
        {
            ClearValue(FontFamilyProperty);
            return;
        }
        try
        {
            FontFamily = new Avalonia.Media.FontFamily(family);
        }
        catch
        {
            ClearValue(FontFamilyProperty);
        }
    }

    private void InitWindowChrome()
    {
        btnWinMinimize.Click += (_, _) => WindowState = WindowState.Minimized;
        btnWinMaximize.Click += (_, _) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        btnWinClose.Click += (_, _) => Close();

        titleBarHost.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
            }
            if (e.Source is Control src)
            {
                var cur = src as Visual;
                while (cur is not null && !ReferenceEquals(cur, titleBarHost))
                {
                    if (cur is Button or TextBox or ComboBox or MenuItem)
                    {
                        return;
                    }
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
                btnWinMaximize.SetValue(ToolTip.TipProperty, isMax ? Loc.Get("V2F_Restore") : Loc.Get("V2F_S414"));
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
                    ? Loc.Get("V2F_KillOff")
                    : Loc.Format("V2F_KillOffFailed", result.Msg));
            }
            catch (Exception ex)
            {
                NoticeManager.Instance.Enqueue(Loc.Format("V2F_KillOffFailed", ex.Message));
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
                NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_KillExiting"));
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
        }
    }

    private void SelectNavTab(int index)
    {
        if (_activeNavIndex == 3 && index != 3 && _settingsView?.HasPendingCoreChanges == true)
        {
            _ = TryLeaveSettingsTabAsync(index);
            return;
        }
        SelectNavTabCore(index);
    }

    private async Task TryLeaveSettingsTabAsync(int targetIndex)
    {
        if (_promptingLeaveSettings || _settingsView is null)
        {
            return;
        }
        _promptingLeaveSettings = true;
        try
        {
            var canLeave = await _settingsView.TryLeaveAsync(async () => await UI.ShowYesNo(
                Loc.Get("V2F_ConfirmLeave")) == ButtonResult.Yes);
            if (canLeave)
            {
                SelectNavTabCore(targetIndex);
            }
        }
        finally
        {
            _promptingLeaveSettings = false;
        }
    }

    private void SelectNavTabCore(int index)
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
        view.TrafficVisibilityChanged += () => _homeView?.ReloadTrafficVisibility();
        view.FontSizeChanged += size => FontSize = size > 0 ? size : 14.5;
        view.FontFamilyChanged += ApplyFontFamily;
        return view;
    }
}
