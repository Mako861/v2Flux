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
            item.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
            {
                _config.UiItem.CurrentTheme = key;
                V2FluxTheme.Apply(key);
                UpdateMarks();
                btnThemeMenu.Flyout?.Hide();
                await ConfigTextHandler.SaveConfig();
            });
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

        miFontSmaller.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            var baseSize = _config.UiItem.CurrentFontSize > 0 ? _config.UiItem.CurrentFontSize : 14;
            await SetFontSizeAsync(Math.Max(10, baseSize - 1));
        });
        miFontLarger.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            var baseSize = _config.UiItem.CurrentFontSize > 0 ? _config.UiItem.CurrentFontSize : 14;
            await SetFontSizeAsync(Math.Min(24, baseSize + 1));
        });
        miFontDefault.Click += (_, _) => V2FluxUiAction.Dispatch(() => SetFontSizeAsync(0));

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

        windowDragStrip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                return;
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
        Closed += (_, _) =>
        {
            _minimalTransitionCts?.Cancel();
            _minimalTransitionCts?.Dispose();
            _minimalTransitionCts = null;
            RestoreLayeredWindow(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        };
    }

    private void InitV2FluxMenu()
    {
        miV2FluxDisarmKs.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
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
        });
        miV2FluxDiagLog.Click += MenuV2FluxDiagnosticLog_Click;
        miV2FluxShowMihomo.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxConfigDialogs.ShowLoadedMihomoAsync(this));
        miV2FluxShowXray.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxConfigDialogs.ShowLoadedXrayAsync(this));
        miV2FluxShowSubRules.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxConfigDialogs.ShowActiveProfileRulesAsync(this));
        miV2FluxConfigEditor.Click += MenuFullConfigTemplate_Click;
        miV2FluxExit.Click += (_, _) => V2FluxUiAction.Dispatch(() =>
            V2FluxUiAction.ExitAsync(async () =>
            {
                if (V2FluxHost.Guard.IsHardKillSwitchArmed)
                {
                    NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_KillExiting"));
                    await V2FluxHost.Guard.OnAppClosingAsync();
                }
            }, () => AppManager.Instance.AppExitAsync(false), () => AppManager.Instance.Shutdown(true)));
    }

    private void EnsureChildViews()
    {
        if (ViewModel is null)
        {
            return;
        }

        if (_homeView is null)
        {
            _homeView = new V2FluxHomeView { DataContext = ViewModel };
            _homeView.NavigateToRulesRequested += () => SelectNavTab(1);
            _homeView.NavigateToMonitorRequested += subTab =>
            {
                SelectNavTab(2);
                EnsureMonitoringView()?.SelectTab(subTab);
            };
            _homeView.NavigateToSettingsSubsRequested += () =>
            {
                SelectNavTab(3);
                _settingsView?.SelectCategory(0);
            };
            _homeView.OpenSubscriptionWorkflowRequested += () => MenuSubscriptionWorkflow_Click(null, new RoutedEventArgs());
            _homeView.MinimalModeChanged += ApplyMinimalWindowMode;
            _homeView.MinimalModeTransitionRequested = TransitionMinimalWindowModeAsync;
        }
    }

    internal static PixelPoint ComputeCenteredPosition(
        PixelPoint currentPos,
        int oldPxW,
        int oldPxH,
        int newPxW,
        int newPxH,
        PixelRect? workingArea)
    {
        var centerX = currentPos.X + (oldPxW / 2);
        var centerY = currentPos.Y + (oldPxH / 2);
        var x = centerX - (newPxW / 2);
        var y = centerY - (newPxH / 2);

        if (workingArea is { } area)
        {
            x = newPxW >= area.Width
                ? area.X
                : Math.Clamp(x, area.X, area.Right - newPxW);
            y = newPxH >= area.Height
                ? area.Y
                : Math.Clamp(y, area.Y, area.Bottom - newPxH);
        }

        return new PixelPoint(x, y);
    }

    private CancellationTokenSource? _minimalTransitionCts;
    private PixelPoint? _savedFullPosition;
    private PixelPoint? _minimalAutoPosition;
    private bool _minimalAddedLayered;
    private IntPtr _minimalOriginalExStyle;
    private const double MinimalFadeOutMs = 130.0;
    private const double MinimalFadeInMs = 210.0;
    private const int GwlExStyle = -20;
    private static readonly IntPtr WsExLayered = new(0x00080000);
    private const uint LwaAlpha = 0x00000002;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtrW(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);

    internal static double EaseInOutSine(double t)
    {
        var c = Math.Clamp(t, 0.0, 1.0);
        return -(Math.Cos(Math.PI * c) - 1.0) / 2.0;
    }

    internal static byte ComputeDissolveAlpha(double progress, bool fadeIn)
    {
        var eased = EaseInOutSine(progress);
        var factor = fadeIn ? eased : 1.0 - eased;
        return (byte)Math.Clamp((int)Math.Round(factor * 255.0), 0, 255);
    }

    private async Task WaitAnimationFrameAsync(CancellationToken token)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = token.Register(() => tcs.TrySetCanceled(token));
        RequestAnimationFrame(_ => tcs.TrySetResult());
        await tcs.Task;
    }

    internal static PixelPoint ClampPositionToWorkingArea(
        PixelPoint pos,
        int pxW,
        int pxH,
        PixelRect? workingArea)
    {
        var x = pos.X;
        var y = pos.Y;
        if (workingArea is { } area)
        {
            x = pxW >= area.Width ? area.X : Math.Clamp(x, area.X, area.Right - pxW);
            y = pxH >= area.Height ? area.Y : Math.Clamp(y, area.Y, area.Bottom - pxH);
        }
        return new PixelPoint(x, y);
    }

    internal void ApplyMinimalWindowMode(bool minimal)
    {
        _minimalTransitionCts?.Cancel();
        _minimalTransitionCts?.Dispose();
        _minimalTransitionCts = null;

        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        RestoreLayeredWindow(hwnd);
        windowChromeBorder.RenderTransform = null;
        windowChromeBorder.Opacity = 1.0;

        ApplyMinimalWindowModeImmediate(minimal);
    }

    private void ApplyMinimalWindowModeImmediate(bool minimal)
    {
        navTabsScroll.IsVisible = !minimal;
        btnV2FluxMenu.IsVisible = !minimal;
        btnThemeMenu.IsVisible = !minimal;
        btnReload.IsVisible = !minimal;
        sepTopBarControls.IsVisible = !minimal;
        btnWinMaximize.IsVisible = !minimal;

        var scale = RenderScaling > 0 ? RenderScaling : 1.0;
        PixelRect? workingArea = null;
        try
        {
            workingArea = (Screens?.ScreenFromWindow(this) ?? Screens?.Primary)?.WorkingArea;
        }
        catch
        {
            workingArea = null;
        }

        var oldPos = Position;
        var oldW = ClientSize.Width > 0 ? ClientSize.Width : (Bounds.Width > 0 ? Bounds.Width : Width);
        var oldH = ClientSize.Height > 0 ? ClientSize.Height : (Bounds.Height > 0 ? Bounds.Height : Height);
        var oldPxW = (int)Math.Round(oldW * scale);
        var oldPxH = (int)Math.Round(oldH * scale);
        if (WindowState == WindowState.Maximized && workingArea is { } maxArea)
        {
            oldPos = maxArea.Position;
            oldPxW = maxArea.Width;
            oldPxH = maxArea.Height;
        }

        double targetW;
        double targetH;
        double finalMinW;
        double finalMinH;
        var restoreMaximized = false;
        PixelPoint targetPos;

        if (minimal)
        {
            if (!_isMinimalWindowMode)
            {
                _savedFullWindowState = WindowState;
                if (WindowState == WindowState.Normal)
                {
                    _savedFullPosition = oldPos;
                    if (oldW >= 860 && oldH >= 600)
                    {
                        _savedFullWidth = oldW;
                        _savedFullHeight = oldH;
                    }
                }
                else
                {
                    _savedFullPosition = null;
                }
                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                }
            }
            _isMinimalWindowMode = true;
            if (_activeNavIndex != 0)
            {
                SelectNavTabCore(0);
            }
            targetW = 460;
            targetH = 580;
            finalMinW = 420;
            finalMinH = 520;
            targetPos = ComputeCenteredPosition(
                oldPos,
                oldPxW,
                oldPxH,
                (int)Math.Round(targetW * scale),
                (int)Math.Round(targetH * scale),
                workingArea);
            _minimalAutoPosition = targetPos;
        }
        else if (_isMinimalWindowMode)
        {
            _isMinimalWindowMode = false;
            targetW = Math.Max(860, _savedFullWidth);
            targetH = Math.Max(600, _savedFullHeight);
            finalMinW = 860;
            finalMinH = 600;
            restoreMaximized = _savedFullWindowState == WindowState.Maximized;

            var targetPxW = (int)Math.Round(targetW * scale);
            var targetPxH = (int)Math.Round(targetH * scale);
            var userDraggedMini = _minimalAutoPosition is { } autoPos
                && (Math.Abs(oldPos.X - autoPos.X) > 4 || Math.Abs(oldPos.Y - autoPos.Y) > 4);

            targetPos = !userDraggedMini && _savedFullPosition is { } savedPos
                ? ClampPositionToWorkingArea(savedPos, targetPxW, targetPxH, workingArea)
                : ComputeCenteredPosition(oldPos, oldPxW, oldPxH, targetPxW, targetPxH, workingArea);
            _minimalAutoPosition = null;
        }
        else
        {
            return;
        }

        // Let Avalonia apply client size and position natively (avoids Win32 outer-rect shrink from DWM borders).
        MinWidth = finalMinW;
        MinHeight = finalMinH;
        Width = targetW;
        Height = targetH;
        Position = targetPos;
        mainSectionHost.Opacity = 1.0;

        if (restoreMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void EnsureLayeredWindow(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }
        var exStyle = GetWindowLongPtrW(hwnd, GwlExStyle);
        if (!_minimalAddedLayered && (exStyle.ToInt64() & WsExLayered.ToInt64()) == 0)
        {
            _minimalOriginalExStyle = exStyle;
            _minimalAddedLayered = true;
            SetWindowLongPtrW(hwnd, GwlExStyle, new IntPtr(exStyle.ToInt64() | WsExLayered.ToInt64()));
        }
        SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
    }

    private void RestoreLayeredWindow(IntPtr hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == IntPtr.Zero)
        {
            return;
        }
        SetLayeredWindowAttributes(hwnd, 0, 255, LwaAlpha);
        if (_minimalAddedLayered)
        {
            _minimalAddedLayered = false;
            SetWindowLongPtrW(hwnd, GwlExStyle, _minimalOriginalExStyle);
        }
    }

    private async Task TransitionMinimalWindowModeAsync(bool minimal, Action applyHomeLayout)
    {
        _minimalTransitionCts?.Cancel();
        _minimalTransitionCts?.Dispose();
        _minimalTransitionCts = null;

        var hwnd = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var canAnimate = OperatingSystem.IsWindows()
            && IsVisible
            && IsLoaded
            && hwnd != IntPtr.Zero
            && WindowState != WindowState.Minimized;

        if (!canAnimate)
        {
            applyHomeLayout();
            ApplyMinimalWindowMode(minimal);
            return;
        }

        var cts = new CancellationTokenSource();
        _minimalTransitionCts = cts;
        var token = cts.Token;

        try
        {
            EnsureLayeredWindow(hwnd);
            windowChromeBorder.RenderTransformOrigin = RelativePoint.Center;
            var outScale = new Avalonia.Media.ScaleTransform(1.0, 1.0);
            var endOutScale = minimal ? 0.96 : 1.025;
            windowChromeBorder.RenderTransform = outScale;

            // Phase 1: Smooth VSync-locked fade-out + directional scale-out (no resize/relayout -> zero DWM stretching).
            var fadeOutWatch = System.Diagnostics.Stopwatch.StartNew();
            while (!token.IsCancellationRequested && IsVisible)
            {
                var progress = Math.Clamp(fadeOutWatch.Elapsed.TotalMilliseconds / MinimalFadeOutMs, 0.0, 1.0);
                var eased = EaseInOutSine(progress);
                var curScale = 1.0 + ((endOutScale - 1.0) * eased);
                outScale.ScaleX = curScale;
                outScale.ScaleY = curScale;
                windowChromeBorder.Opacity = 1.0 - eased;
                SetLayeredWindowAttributes(hwnd, 0, ComputeDissolveAlpha(progress, fadeIn: false), LwaAlpha);
                if (progress >= 1.0)
                {
                    break;
                }
                await WaitAnimationFrameAsync(token);
            }

            if (token.IsCancellationRequested || !ReferenceEquals(_minimalTransitionCts, cts))
            {
                return;
            }

            // Phase 2: Atomic swap while invisible (alpha = 0, Opacity = 0).
            SetLayeredWindowAttributes(hwnd, 0, 0, LwaAlpha);
            windowChromeBorder.Opacity = 0.0;
            applyHomeLayout();
            ApplyMinimalWindowModeImmediate(minimal);

            // Wait two VSync frames so Avalonia and DXGI finish presenting the crisp final window size.
            await WaitAnimationFrameAsync(token);
            await WaitAnimationFrameAsync(token);

            if (token.IsCancellationRequested || !ReferenceEquals(_minimalTransitionCts, cts))
            {
                return;
            }

            // Phase 3: Smooth VSync-locked fade-in + subtle directional scale settle.
            var startInScale = minimal ? 1.04 : 0.955;
            var inScale = new Avalonia.Media.ScaleTransform(startInScale, startInScale);
            windowChromeBorder.RenderTransform = inScale;

            var fadeInWatch = System.Diagnostics.Stopwatch.StartNew();
            while (!token.IsCancellationRequested && IsVisible)
            {
                var progress = Math.Clamp(fadeInWatch.Elapsed.TotalMilliseconds / MinimalFadeInMs, 0.0, 1.0);
                var eased = EaseInOutSine(progress);
                var curScale = startInScale + ((1.0 - startInScale) * eased);
                inScale.ScaleX = curScale;
                inScale.ScaleY = curScale;
                windowChromeBorder.Opacity = eased;
                SetLayeredWindowAttributes(hwnd, 0, ComputeDissolveAlpha(progress, fadeIn: true), LwaAlpha);
                if (progress >= 1.0)
                {
                    break;
                }
                await WaitAnimationFrameAsync(token);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer transition superseded this one.
        }
        finally
        {
            if (ReferenceEquals(_minimalTransitionCts, cts))
            {
                _minimalTransitionCts = null;
                windowChromeBorder.RenderTransform = null;
                windowChromeBorder.Opacity = 1.0;
                mainSectionHost.Opacity = 1.0;
                RestoreLayeredWindow(hwnd);
            }
            cts.Dispose();
        }
    }

    private V2FluxMonitoringView? EnsureMonitoringView()
    {
        if (ViewModel is null)
        {
            return _monitoringView;
        }
        _msgView ??= new V2FluxMsgView { DataContext = ViewModel.MsgViewModel };
        _clashProxiesView ??= new V2FluxClashProxiesView { DataContext = ViewModel.ClashProxiesViewModel };
        _clashConnectionsView ??= new ClashConnectionsView { DataContext = ViewModel.ClashConnectionsViewModel };
        if (_monitoringView is null)
        {
            _monitoringView = new V2FluxMonitoringView();
            _monitoringView.AttachViews(_msgView, _clashConnectionsView, _clashProxiesView, ViewModel.ClashConnectionsViewModel);
            _monitoringView.ActiveTabChanged += _ => UpdateConnectionsProcessLookup();
            _monitoringView.ExportDiagLogRequested += () => MenuV2FluxDiagnosticLog_Click(null, new RoutedEventArgs());
        }
        return _monitoringView;
    }

    private V2FluxHelpView EnsureHelpView()
    {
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
        return _helpView;
    }

    private CheckUpdateView EnsureCheckUpdateView()
        => _checkUpdateView ??= new CheckUpdateView { ViewModel = ViewModel?.CheckUpdateViewModel };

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
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"MainWindow.TryLeaveSettingsTabAsync: {ex.GetType().Name}");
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
                mainSectionHost.Content = EnsureMonitoringView();
                break;
            case 3:
                mainSectionHost.Content = _settingsView ??= CreateSettingsView();
                break;
            case 4:
                mainSectionHost.Content = EnsureHelpView();
                break;
            case 5:
                AppEvents.HasUpdateNotified.Publish(false);
                mainSectionHost.Content = EnsureCheckUpdateView();
                break;
            default:
                mainSectionHost.Content = _homeView;
                break;
        }
        UpdateConnectionsProcessLookup();
    }

    private bool _connectionsProcessLookupActive;

    private void UpdateConnectionsProcessLookup()
    {
        var active = _activeNavIndex == 2 && _monitoringView?.ActiveTabIndex == 1;
        if (active == _connectionsProcessLookupActive)
        {
            return;
        }
        _connectionsProcessLookupActive = active;
        _ = ServiceLib.V2Flux.Application.ConnectionService.SetProcessLookupActiveAsync(active);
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
