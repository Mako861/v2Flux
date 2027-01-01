#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Media;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxHomeView
{
    private void BtnSubPortal_Click(object? sender, RoutedEventArgs e)
    {
        var sub = ViewModel?.ProfilesViewModel.SelectedSub;
        var meta = GetSubMetadata(sub);
        var url = meta?.WebPageUrl ?? sub?.MoreUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            ProcUtils.ProcessStart(url);
        }
    }

    private void BtnSubSupport_Click(object? sender, RoutedEventArgs e)
    {
        var meta = GetSubMetadata(ViewModel?.ProfilesViewModel.SelectedSub);
        if (!string.IsNullOrWhiteSpace(meta?.SupportUrl))
        {
            ProcUtils.ProcessStart(meta.SupportUrl);
        }
    }

    private SubHeaderMetadata? GetSubMetadata(SubItem? sub)
    {
        if (sub is null || string.IsNullOrWhiteSpace(sub.Id))
        {
            return null;
        }
        return _config.V2FluxItem?.SubMetadata?.TryGetValue(sub.Id, out var meta) == true ? meta : null;
    }

    private static string FormatTrafficBytes(long bytes)
        => SubscriptionHeaderParser.FormatBytes(
            bytes,
            Loc.Get("V2F_UnitB"),
            Loc.Get("V2F_UnitKB"),
            Loc.Get("V2F_UnitMB"),
            Loc.Get("V2F_UnitGB"),
            Loc.Get("V2F_UnitTB"));

    private SubHeaderMetadata? ResolveHeroSubMetadata()
    {
        var activeProfile = ViewModel?.ProfilesViewModel.ProfileItems.FirstOrDefault(p => p.IsActive)
            ?? ViewModel?.ProfilesViewModel.SelectedProfile;
        if (!string.IsNullOrWhiteSpace(activeProfile?.Subid)
            && _config.V2FluxItem?.SubMetadata?.TryGetValue(activeProfile.Subid, out var activeMeta) == true
            && SubscriptionHeaderParser.HasTrafficInfo(activeMeta))
        {
            return activeMeta;
        }

        var subMeta = GetSubMetadata(ViewModel?.ProfilesViewModel.SelectedSub);
        return SubscriptionHeaderParser.HasTrafficInfo(subMeta) ? subMeta : null;
    }

    public void ReloadSubscriptionTrafficDisplay() => UpdateSubscriptionCard();

    private void UpdateHeroTrafficBar() => ApplyHeroTrafficQuota(ResolveHeroSubMetadata());

    internal void ApplyHeroTrafficQuota(SubHeaderMetadata? meta)
    {
        var mode = (_config.V2FluxItem ??= new()).GetEffectiveSubscriptionTrafficDisplayMode();
        var visibleByMode = mode != "sub_card"
            && !(mode == "hide_if_unlimited" && meta is not null && meta.TotalBytes <= 0);
        ApplyTrafficQuotaBar(
            meta,
            visibleByMode,
            panelHeroTrafficQuota,
            txtHeroTrafficUsed,
            txtHeroTrafficRemaining,
            txtHeroTrafficLimit,
            icoHeroTrafficUnlimited,
            gridHeroTrafficBar,
            barHeroTrafficUsed,
            barHeroTrafficRemaining);
    }

    private void ApplyTrafficQuotaBar(
        SubHeaderMetadata? meta,
        bool visibleByMode,
        StackPanel panel,
        TextBlock txtUsed,
        TextBlock txtRemaining,
        TextBlock txtLimit,
        PathIcon icoUnlimited,
        Grid gridBar,
        Border barUsed,
        Border barRemaining)
    {
        if (!visibleByMode || !SubscriptionHeaderParser.HasTrafficInfo(meta))
        {
            panel.IsVisible = false;
            return;
        }

        var used = Math.Max(0, meta!.UploadBytes) + Math.Max(0, meta.DownloadBytes);
        var usedText = FormatTrafficBytes(used);
        txtUsed.Text = usedText;
        ToolTip.SetTip(txtUsed, Loc.Format("V2F_TrafficUsedTip", usedText));

        if (meta.TotalBytes > 0)
        {
            var remaining = Math.Max(0, meta.TotalBytes - used);
            var ratio = Math.Clamp((double)used / meta.TotalBytes, 0.0, 1.0);
            var remText = FormatTrafficBytes(remaining);
            var limitText = FormatTrafficBytes(meta.TotalBytes);
            var remainingBrush = ResolveBrush("V2FluxSuccessBrush");

            txtRemaining.Text = remText;
            txtRemaining.IsVisible = true;
            txtRemaining.Foreground = remainingBrush;
            ToolTip.SetTip(txtRemaining, Loc.Format("V2F_TrafficRemainingTip", remText));

            txtLimit.Text = limitText;
            txtLimit.IsVisible = true;
            ToolTip.SetTip(txtLimit, Loc.Format("V2F_TrafficLimitTip", limitText));

            icoUnlimited.IsVisible = false;

            var usedBrushKey = ratio >= 0.95
                ? "V2FluxDangerBrush"
                : ratio >= 0.80
                    ? "V2FluxWarningBrush"
                    : "V2FluxAccentBrush";
            barUsed.Background = ResolveBrush(usedBrushKey);
            barRemaining.Background = remainingBrush;
            barRemaining.Opacity = 0.85;

            if (ratio <= 0.0001)
            {
                gridBar.ColumnDefinitions =
                [
                    new ColumnDefinition(0, GridUnitType.Pixel),
                    new ColumnDefinition(1, GridUnitType.Star)
                ];
                gridBar.ColumnSpacing = 0;
                barUsed.IsVisible = false;
                barRemaining.IsVisible = true;
            }
            else if (ratio >= 0.9999)
            {
                gridBar.ColumnDefinitions =
                [
                    new ColumnDefinition(1, GridUnitType.Star),
                    new ColumnDefinition(0, GridUnitType.Pixel)
                ];
                gridBar.ColumnSpacing = 0;
                barUsed.IsVisible = true;
                barRemaining.IsVisible = false;
            }
            else
            {
                var visRatio = Math.Clamp(ratio, 0.02, 0.98);
                gridBar.ColumnDefinitions =
                [
                    new ColumnDefinition(visRatio, GridUnitType.Star),
                    new ColumnDefinition(1.0 - visRatio, GridUnitType.Star)
                ];
                gridBar.ColumnSpacing = 2;
                barUsed.IsVisible = true;
                barRemaining.IsVisible = true;
            }
        }
        else
        {
            txtRemaining.Text = string.Empty;
            txtRemaining.IsVisible = false;
            txtLimit.Text = string.Empty;
            txtLimit.IsVisible = false;
            icoUnlimited.IsVisible = true;
            ToolTip.SetTip(icoUnlimited, Loc.Get("V2F_TrafficUnlimitedTip"));

            gridBar.ColumnDefinitions =
            [
                new ColumnDefinition(0, GridUnitType.Pixel),
                new ColumnDefinition(1, GridUnitType.Star)
            ];
            gridBar.ColumnSpacing = 0;
            barUsed.IsVisible = false;
            barRemaining.IsVisible = true;
            barRemaining.Background = ResolveBrush("V2FluxSuccessBrush");
            barRemaining.Opacity = 0.40;
        }

        panel.IsVisible = true;
    }

    private async Task TryShowExpiryReminderAsync(string? targetSubId = null)
    {
        try
        {
            if (ViewModel is null)
            {
                return;
            }

            IEnumerable<SubItem> candidates;
            if (targetSubId is null)
            {
                var selected = ViewModel.ProfilesViewModel.SelectedSub;
                candidates = selected is not null && !string.IsNullOrWhiteSpace(selected.Id) ? [selected] : [];
            }
            else if (targetSubId.Length > 0)
            {
                var match = ViewModel.ProfilesViewModel.SubItems.FirstOrDefault(s => s.Id == targetSubId);
                candidates = match is not null ? [match] : [];
            }
            else
            {
                candidates = ViewModel.ProfilesViewModel.SubItems.Where(s => !string.IsNullOrWhiteSpace(s.Id)).ToList();
            }

            _config.V2FluxItem ??= new();
            _config.V2FluxItem.ExpiryReminderShownBucket ??= [];

            foreach (var sub in candidates)
            {
                var meta = GetSubMetadata(sub);
                if (meta is null || meta.ExpireUnixSeconds <= 0)
                {
                    continue;
                }

                _config.V2FluxItem.ExpiryReminderShownBucket.TryGetValue(sub.Id, out var lastBucket);
                var notice = SubscriptionExpiryReminder.Evaluate(
                    meta.ExpireUnixSeconds,
                    DateTimeOffset.UtcNow,
                    lastBucket,
                    sub.Remarks,
                    meta.Announce ?? sub.Memo,
                    meta.WebPageUrl ?? sub.MoreUrl,
                    meta.SupportUrl);
                if (notice is null)
                {
                    continue;
                }

                _config.V2FluxItem.ExpiryReminderShownBucket[sub.Id] = notice.Bucket;
                await ConfigTextHandler.SaveConfig();

                if (TopLevel.GetTopLevel(this) is Window owner)
                {
                    await new V2FluxExpiryReminderWindow(notice).ShowDialog(owner);
                }
                // Show at most one due reminder at a time to avoid stacking modal dialogs.
                break;
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("ExpiryReminder", ex);
        }
    }

    private void ApplyKillSwitchModeVisual(KillSwitchMode mode)
    {
        btnKsOff.Classes.Set("active", mode == KillSwitchMode.Off);
        btnKsTunnel.Classes.Set("active", mode == KillSwitchMode.TunnelOnly);
        btnKsStrict.Classes.Set("active", mode == KillSwitchMode.Strict);
        txtKillSwitchDesc.Text = mode switch
        {
            KillSwitchMode.Strict => Loc.Get("V2F_KsModeStrictDesc"),
            KillSwitchMode.TunnelOnly => Loc.Get("V2F_KsModeTunnelDesc"),
            _ => Loc.Get("V2F_KsModeOffDesc"),
        };
    }

    private void UpdateHeroAndBanner()
    {
        var status = StatusBarViewModel.Instance;

        _updatingOrb = true;
        try { btnVpnPower.IsChecked = status.EnableTun; }
        finally { _updatingOrb = false; }

        if (!V2FluxKillSwitchUiActions.IsSettingMode)
        {
            ApplyKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode);
        }

        var isConnected = status.EnableTun && status.HealthState == ClientHealthState.Success && !status.IsHealthBusy;
        _home.UpdateConnection(
            isConnected,
            ConnectionService.Instance.IsManagedCoreRunning,
            DateTimeOffset.UtcNow);
        var isBusy = !isConnected && (status.IsHealthBusy || (status.EnableTun && status.HealthState == ClientHealthState.Info));
        icoVpnPower.Classes.Set("orb-on", isConnected);
        icoVpnPower.Classes.Set("orb-busy", isBusy);
        orbGlowAura.Classes.Set("orb-on", isConnected);
        orbAccentRing.Classes.Set("orb-on", isConnected);

        if (isConnected)
        {
            txtOrbLabel.Text = Loc.Get("V2F_VpnOn");
            txtOrbSub.Text = Loc.Get("V2F_TurnOff");
        }
        else if (isBusy)
        {
            txtOrbLabel.Text = Loc.Get("V2F_Connecting");
            txtOrbSub.Text = Loc.Get("V2F_Wait");
        }
        else
        {
            txtOrbLabel.Text = Loc.Get("V2F_S053");
            txtOrbSub.Text = Loc.Get("V2F_S054");
        }

        if (status.IsHealthBusy)
        {
            txtHealthTitle.Text = Loc.Get("V2F_Applying");
            txtHealthDetail.Text = string.IsNullOrWhiteSpace(status.HealthBusyDetail)
                ? Loc.Get("V2F_SettingUp")
                : status.HealthBusyDetail;
            dotHealth.Classes.Set("banner-ok", false);
            dotHealth.Classes.Set("banner-warn", false);
            dotHealth.Classes.Set("banner-err", false);
            statusBanner.Classes.Set("banner-ok", false);
            statusBanner.Classes.Set("banner-warn", false);
            statusBanner.Classes.Set("banner-err", false);
            prgHealthBusy.IsVisible = true;
            btnBannerDisarmKs.IsVisible = false;
            btnDisarmKs.IsVisible = false;
        }
        else
        {
            prgHealthBusy.IsVisible = false;
            var selected = ViewModel?.ProfilesViewModel.SelectedProfile;
            if (!status.EnableTun && selected is not null && !string.IsNullOrWhiteSpace(selected.Remarks))
            {
                txtHealthTitle.Text = Loc.Format("V2F_Selected", selected.Remarks);
                txtHealthDetail.Text = status.HealthDetail;
            }
            else
            {
                txtHealthTitle.Text = status.HealthTitle;
                txtHealthDetail.Text = status.HealthDetail;
            }

            var isOk = status.HealthState == ClientHealthState.Success;
            var isWarn = status.HealthState == ClientHealthState.Warning;
            var isErr = status.HealthState == ClientHealthState.Error;
            dotHealth.Classes.Set("banner-ok", isOk);
            dotHealth.Classes.Set("banner-warn", isWarn);
            dotHealth.Classes.Set("banner-err", isErr);
            statusBanner.Classes.Set("banner-ok", isOk);
            statusBanner.Classes.Set("banner-warn", isWarn);
            statusBanner.Classes.Set("banner-err", isErr);

            var showDisarm = status.HealthState == ClientHealthState.Error && status.KillSwitchOn;
            btnBannerDisarmKs.IsVisible = showDisarm;
            btnDisarmKs.IsVisible = showDisarm;
        }

        UpdateConnectionTimer();
    }

    internal void SetCheckConnBusy(bool busy)
    {
        icoCheckConn.IsVisible = !busy;
        icoCheckConnSpin.IsVisible = busy;
        icoCheckConnSpin.Classes.Set("spinning", busy);
        txtCheckConn.Text = Loc.Get(busy ? "V2F_CheckingPing" : "V2F_CheckPing");
    }

    private void BtnCheckConn_Click(object? sender, EventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_checkingConn || ViewModel is null)
        {
            return;
        }
        _checkingConn = true;
        SetCheckConnBusy(true);
        try
        {
            var pvm = ViewModel.ProfilesViewModel;
            var active = pvm.ProfileItems.FirstOrDefault(p => p.IsActive) ?? pvm.SelectedProfile;
            if (StatusBarViewModel.Instance.EnableTun)
            {
                var res = await StatusBarViewModel.Instance.TestServerAvailability();
                if (res is { Time: > 0 } && active is not null)
                {
                    await pvm.SetSpeedTestResult(new SpeedTestResult
                    {
                        IndexId = active.IndexId,
                        Delay = res.Time.ToString()
                    });
                    UpdateActiveServerPill();
                    return;
                }
            }
            if (active is not null)
            {
                pvm.SelectedProfile = active;
                pvm.SelectedProfiles = [active];
                await pvm.ServerSpeedtest(ESpeedActionType.Realping);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxHomeView.BtnCheckConn", ex);
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_CheckFailed"));
        }
        finally
        {
            _checkingConn = false;
            SetCheckConnBusy(false);
        }
    });

    private void UpdateActiveServerPill()
    {
        var activeProfile = ViewModel?.ProfilesViewModel.ProfileItems.FirstOrDefault(p => p.IsActive)
            ?? ViewModel?.ProfilesViewModel.SelectedProfile;
        var remark = activeProfile?.Remarks;
        if (string.IsNullOrWhiteSpace(remark))
        {
            var display = StatusBarViewModel.Instance.RunningServerDisplay;
            remark = !string.IsNullOrWhiteSpace(display) && display != "-" ? display : null;
        }

        if (string.IsNullOrWhiteSpace(remark))
        {
            imgActiveFlag.IsVisible = false;
            txtActiveFlag.IsVisible = true;
            txtActiveFlag.Text = "?";
            txtActiveServerName.Text = Loc.Get("V2F_S058");
            txtActiveProto.IsVisible = false;
            txtActivePing.Text = "–";
            UpdateHeroTrafficBar();
            return;
        }

        var code = V2FluxDisplayHelpers.ExtractCountryCode(remark);
        var flag = V2FluxFlagHelper.GetFlag(code);
        imgActiveFlag.Source = flag;
        imgActiveFlag.IsVisible = flag is not null;
        txtActiveFlag.IsVisible = flag is null;
        txtActiveFlag.Text = "?";

        var cleanRemark = V2FluxDisplayHelpers.StripLeadingFlag(remark);
        txtActiveServerName.Text = string.IsNullOrWhiteSpace(cleanRemark) ? remark : cleanRemark;

        if (activeProfile is not null && activeProfile.ConfigType != EConfigType.Custom)
        {
            txtActiveProto.Text = activeProfile.ConfigType.ToString();
            txtActiveProto.IsVisible = true;
        }
        else
        {
            txtActiveProto.IsVisible = false;
        }

        if (activeProfile is not null && activeProfile.Delay > 0)
        {
            txtActivePing.Text = Loc.Format("V2F_Latency", activeProfile.Delay);
            pillActivePing.Background = ResolveBrush(activeProfile.Delay < 120 ? "V2FluxSuccessSoftBrush" : activeProfile.Delay < 300 ? "V2FluxWarningSoftBrush" : "V2FluxDangerBgBrush");
            pillActivePing.BorderBrush = ResolveBrush(activeProfile.Delay < 120 ? "V2FluxSuccessBrush" : activeProfile.Delay < 300 ? "V2FluxWarningBrush" : "V2FluxDangerBrush");
            txtActivePing.Foreground = ResolveBrush(activeProfile.Delay < 120 ? "V2FluxSuccessBrush" : activeProfile.Delay < 300 ? "V2FluxWarningBrush" : "V2FluxDangerBrush");
        }
        else
        {
            txtActivePing.Text = "–";
            pillActivePing.Background = ResolveBrush("V2FluxSurfaceSubtleBrush");
            pillActivePing.BorderBrush = ResolveBrush("V2FluxBorderBrush");
            txtActivePing.Foreground = ResolveBrush("V2FluxMutedBrush");
        }

        UpdateHeroTrafficBar();
    }

    private void UpdateRoutingUi()
    {
        var status = StatusBarViewModel.Instance;
        panelRoutingV2Flux.IsVisible = status.IsV2FluxRoutingMode;
        cmbRouting.IsVisible = !status.IsV2FluxRoutingMode;
        txtHomeRouteTitle.Text = status.IsV2FluxRoutingMode ? "v2Flux" : "v2RayN";
        txtRouteNote.Text = status.IsV2FluxRoutingMode
            ? (status.IsV2FluxGlobalMode
                ? Loc.Get("V2F_GlobalHint")
                : Loc.Get("V2F_S065"))
            : Loc.Get("V2F_ClassicRouting");

        btnRouteRules.Classes.Set("active", status.IsV2FluxRoutingMode && !status.IsV2FluxGlobalMode);
        btnRouteGlobal.Classes.Set("active", status.IsV2FluxRoutingMode && status.IsV2FluxGlobalMode);
        btnHeroRouteRules.Classes.Set("active", status.IsV2FluxRoutingMode && !status.IsV2FluxGlobalMode);
        btnHeroRouteGlobal.Classes.Set("active", status.IsV2FluxRoutingMode && status.IsV2FluxGlobalMode);
        panelHeroMinimalRouting.IsVisible = (_config.V2FluxItem?.MinimalHomeMode == true) && status.IsV2FluxRoutingMode;
    }

    private void BtnMinimalMode_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var next = !(_config.V2FluxItem?.MinimalHomeMode == true);
        _config.V2FluxItem ??= new();
        _config.V2FluxItem.MinimalHomeMode = next;
        if (MinimalModeTransitionRequested is { } transition)
        {
            await transition(next, () => ApplyMinimalModeCore(notifyWindow: false));
        }
        else
        {
            ApplyMinimalMode();
        }
        V2FluxUiAction.Dispatch(() => StatisticsManager.Instance.Reconfigure(_config));
        try
        {
            var saveResult = await _home.SetMinimalModeAsync(next);
            if (saveResult != 0)
            {
                Logging.SaveLog($"{nameof(V2FluxHomeView)}.SetMinimalModeAsync returned {saveResult}");
                NoticeManager.Instance.Enqueue(Loc.Get("V2F_SaveError"));
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(nameof(V2FluxHomeView), ex);
            NoticeManager.Instance.Enqueue(ex.Message);
        }
    });

    private static readonly Geometry CompressIconGeometry = Geometry.Parse(
        "M4 14h6v6H8v-2.6L4.4 21 3 19.6 6.6 16H4v-2zm16-4h-6V4h2v2.6L19.6 3 21 4.4 17.4 8H20v2z");

    private static readonly Geometry ExpandIconGeometry = Geometry.Parse(
        "M15 3h6v6h-2V6.4l-4.6 4.6-1.4-1.4L17.6 5H15V3zM9 21H3v-6h2v2.6l4.6-4.6 1.4 1.4L6.4 19H9v2z");

    internal void ApplyMinimalMode() => ApplyMinimalModeCore(notifyWindow: true);

    internal void ApplyMinimalModeCore(bool notifyWindow)
    {
        var minimal = _config.V2FluxItem?.MinimalHomeMode == true;
        colServers.IsVisible = !minimal;
        colRight.IsVisible = !minimal;
        cardProtection.IsVisible = !minimal;
        txtMinimalMode.Text = Loc.Get(minimal ? "V2F_FullMode" : "V2F_MinimalMode");
        icoMinimalMode.Data = minimal ? ExpandIconGeometry : CompressIconGeometry;
        panelHeroMinimalRouting.IsVisible = minimal && StatusBarViewModel.Instance.IsV2FluxRoutingMode;
        homeRootGrid.Margin = minimal ? new Thickness(10, 8, 10, 10) : new Thickness(16, 12, 16, 16);

        if (minimal)
        {
            homeRootGrid.ColumnDefinitions = ColumnDefinitions.Parse("*");
            homeRootGrid.RowDefinitions = RowDefinitions.Parse("*");
            homeRootGrid.ColumnSpacing = 0;
            homeRootGrid.RowSpacing = 0;
            Grid.SetRow(colHero, 0);
            Grid.SetColumn(colHero, 0);
            colHero.MaxWidth = double.PositiveInfinity;
            colHero.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            StopTrafficSampler();
        }
        else
        {
            colHero.MaxWidth = double.PositiveInfinity;
            _responsiveMode = -1;
            ApplyResponsiveLayout(Bounds.Width > 0 ? Bounds.Width : 1280);
            ApplyTrafficVisibility(_config.V2FluxItem?.HideHomeTraffic == true);
        }

        if (notifyWindow)
        {
            MinimalModeChanged?.Invoke(minimal);
        }
    }

    private void PillActiveServer_Tapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }
        var activeId = _config.IndexId;
        var items = _serverRows.Count > 0
            ? _serverRows.Select(r => (r.Profile.IndexId, Label: r.Profile.Remarks ?? string.Empty)).ToList()
            : ViewModel.ProfilesViewModel.ProfileItems.Select(p => (p.IndexId, Label: p.Remarks ?? string.Empty)).ToList();
        if (items.Count == 0)
        {
            return;
        }

        var stack = new StackPanel { Spacing = 2, MinWidth = Math.Max(260, pillActiveServer.Bounds.Width - 24) };
        var flyout = new Flyout
        {
            Placement = Avalonia.Controls.PlacementMode.TopEdgeAlignedLeft,
            Content = new ScrollViewer
            {
                MaxHeight = 320,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                Content = stack
            }
        };

        foreach (var (indexId, label) in items)
        {
            var isCurrent = string.Equals(indexId, activeId, StringComparison.Ordinal);
            var btn = new Button
            {
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(10, 7),
                Content = isCurrent ? $"✓ {label}" : label
            };
            btn.Classes.Add("v2f-nav-tab");
            if (isCurrent)
            {
                btn.Classes.Add("active");
            }
            var capturedId = indexId;
            btn.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
            {
                flyout.Hide();
                if (!string.Equals(capturedId, _config.IndexId, StringComparison.Ordinal))
                {
                    await ViewModel.ProfilesViewModel.SetDefaultServer(capturedId);
                }
            });
            stack.Children.Add(btn);
        }

        flyout.ShowAt(pillActiveServer);
    }

    private void UpdateSubscriptionCard()
    {
        if (ViewModel is null)
        {
            return;
        }
        var sub = ViewModel.ProfilesViewModel.SelectedSub;

        txtSubTitle.Text = sub is null || string.IsNullOrWhiteSpace(sub.Remarks) ? Loc.Get("V2F_S066") : sub.Remarks;
        var isManaged = sub?.IsV2FluxManaged == true;
        txtSubMode.Text = sub is null ? Loc.Get("V2F_All") : isManaged ? "v2Flux" : "v2RayN";

        if (sub is not null && sub.UpdateTime > 0)
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(sub.UpdateTime).ToLocalTime();
                var diff = DateTimeOffset.Now - dt;
                txtSubUpdatedAt.Text = diff.TotalMinutes < 1
                    ? Loc.Get("V2F_UpdatedNow")
                    : diff.TotalHours < 1
                        ? Loc.Format("V2F_UpdatedMinutes", (int)diff.TotalMinutes)
                        : Loc.Format("V2F_UpdatedDate", dt);
            }
            catch { txtSubUpdatedAt.Text = Loc.Get("V2F_S067"); }
        }
        else
        {
            txtSubUpdatedAt.Text = Loc.Get("V2F_S067");
        }

        var meta = GetSubMetadata(sub);
        var trafficDisplayMode = (_config.V2FluxItem ??= new()).GetEffectiveSubscriptionTrafficDisplayMode();
        var showInSubCard = trafficDisplayMode is ("sub_card" or "both");
        ApplyTrafficQuotaBar(
            meta,
            showInSubCard,
            panelSubQuota,
            txtSubQuotaUsed,
            txtSubQuotaRemaining,
            txtSubQuotaLimit,
            icoSubQuotaUnlimited,
            gridSubQuotaBar,
            barSubQuotaUsed,
            barSubQuotaRemaining);

        if (meta is not null && meta.ExpireUnixSeconds > 0)
        {
            try
            {
                var exp = DateTimeOffset.FromUnixTimeSeconds(meta.ExpireUnixSeconds).ToLocalTime();
                var daysLeft = (int)Math.Ceiling((exp - DateTimeOffset.Now).TotalDays);
                txtSubDaysLeft.Text = daysLeft > 0 ? Loc.Format("V2F_DaysLeft", daysLeft) : Loc.Get("V2F_Expired");
                txtSubExpire.Text = exp.ToString("dd.MM.yyyy");
            }
            catch
            {
                txtSubDaysLeft.Text = Loc.Get("V2F_S070");
                txtSubExpire.Text = "–";
            }
        }
        else
        {
            txtSubDaysLeft.Text = Loc.Get("V2F_S070");
            txtSubExpire.Text = Loc.Get("V2F_NoExpiry");
        }

        var intervalHours = sub?.AutoUpdateInterval ?? 0;
        txtSubAutoUpdate.Text = intervalHours > 0
            ? (intervalHours >= 60 ? Loc.Format("V2F_EveryHours", Math.Max(1, intervalHours / 60)) : Loc.Format("V2F_EveryMinutes", intervalHours))
            : Loc.Get("V2F_S072");

        var memo = (meta?.Announce ?? sub?.Memo)?.Trim();
        boxAnnounce.IsVisible = !string.IsNullOrEmpty(memo);
        txtAnnounce.Text = memo ?? string.Empty;

        btnSubPortal.IsVisible = !string.IsNullOrWhiteSpace(meta?.WebPageUrl ?? sub?.MoreUrl);
        btnSubSupport.IsVisible = !string.IsNullOrWhiteSpace(meta?.SupportUrl);
        panelSubLinks.IsVisible = btnSubPortal.IsVisible || btnSubSupport.IsVisible;

        UpdateHeroTrafficBar();
    }

    internal static (string Text, double PillWidth) FormatConnectionTimer(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var totalHours = (int)elapsed.TotalHours;
        var text = $"{totalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        var hourDigits = totalHours.ToString(System.Globalization.CultureInfo.InvariantCulture).Length;
        var pillWidth = hourDigits switch
        {
            <= 2 => 136.0,
            3 => 148.0,
            4 => 160.0,
            _ => 160.0 + (hourDigits - 4) * 12.0,
        };
        return (text, pillWidth);
    }

    internal void ApplyConnectionTimer(TimeSpan elapsed)
    {
        var (text, width) = FormatConnectionTimer(elapsed);
        txtConnTimer.Text = text;
        if (Math.Abs(pillConnTimer.Width - width) > 0.1)
        {
            pillConnTimer.Width = width;
        }
    }

    private void UpdateConnectionTimer()
    {
        if (_home.ConnectedSince is not { } since)
        {
            ApplyConnectionTimer(TimeSpan.Zero);
            return;
        }

        ApplyConnectionTimer(DateTimeOffset.UtcNow - since);
    }

    private void OnThemeChanged(string? _)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            RefreshThemeBrushes();
        }
        else
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshThemeBrushes);
        }
    }

    private void RefreshThemeBrushes()
    {
        foreach (var row in _serverRows)
        {
            row.UpdatePing(ResolveBrush);
            row.UpdateUdp(ResolveBrush);
        }
        UpdateHeroAndBanner();
        UpdateActiveServerPill();
        UpdateSubscriptionCard();
    }

    private IBrush ResolveBrush(string resourceKey)
        => V2FluxBrushes.Resolve(this, resourceKey) ?? Brushes.Gray;
}
