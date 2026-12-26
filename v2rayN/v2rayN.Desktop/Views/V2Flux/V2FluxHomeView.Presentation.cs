using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Media;
using ServiceLib.V2Flux;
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

    private void UpdateHeroAndBanner()
    {
        var status = StatusBarViewModel.Instance;

        _updatingOrb = true;
        try { btnVpnPower.IsChecked = status.EnableTun; }
        finally { _updatingOrb = false; }

        _updatingKillSwitch = true;
        try { tglKillSwitch.IsChecked = status.KillSwitchOn; }
        finally { _updatingKillSwitch = false; }

        txtKillSwitchDesc.Text = status.KillSwitchOn
            ? Loc.Get("V2F_KillOnHint")
            : Loc.Get("V2F_S061");

        var isConnected = status.EnableTun && status.HealthState == ClientHealthState.Success && !status.IsHealthBusy;
        if (isConnected)
        {
            _connectedSince ??= DateTimeOffset.UtcNow;
            txtOrbLabel.Text = Loc.Get("V2F_VpnOn");
            txtOrbSub.Text = Loc.Get("V2F_TurnOff");
            icoVpnPower.Foreground = ResolveBrush("V2FluxSuccessBrush");
            orbGlowAura.Fill = ResolveBrush("V2FluxOrbOnGlowBrush");
        }
        else if (status.IsHealthBusy || (status.EnableTun && status.HealthState == ClientHealthState.Info))
        {
            _connectedSince = null;
            txtOrbLabel.Text = Loc.Get("V2F_Connecting");
            txtOrbSub.Text = Loc.Get("V2F_Wait");
            icoVpnPower.Foreground = ResolveBrush("V2FluxAccentBrush");
            orbGlowAura.Fill = ResolveBrush("V2FluxOrbGlowBrush");
        }
        else
        {
            _connectedSince = null;
            txtOrbLabel.Text = Loc.Get("V2F_S053");
            txtOrbSub.Text = Loc.Get("V2F_S054");
            icoVpnPower.Foreground = ResolveBrush("V2FluxTextStrongBrush");
            orbGlowAura.Fill = ResolveBrush("V2FluxOrbGlowBrush");
        }

        if (status.IsHealthBusy)
        {
            txtHealthTitle.Text = Loc.Get("V2F_Applying");
            txtHealthDetail.Text = string.IsNullOrWhiteSpace(status.HealthBusyDetail)
                ? Loc.Get("V2F_SettingUp")
                : status.HealthBusyDetail;
            dotHealth.Fill = ResolveBrush("V2FluxAccentBrush");
            statusBanner.Background = ResolveBrush("V2FluxAccentSoftBrush");
            statusBanner.BorderBrush = ResolveBrush("V2FluxAccentBorderBrush");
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

            var (dotKey, bgKey, borderKey) = status.HealthState switch
            {
                ClientHealthState.Success => ("V2FluxSuccessBrush", "V2FluxSuccessSoftBrush", "V2FluxSuccessBrush"),
                ClientHealthState.Warning => ("V2FluxWarningBrush", "V2FluxWarningSoftBrush", "V2FluxWarningBrush"),
                ClientHealthState.Error => ("V2FluxDangerBrush", "V2FluxDangerBgBrush", "V2FluxDangerBrush"),
                _ => ("V2FluxAccentBrush", "V2FluxAccentSoftBrush", "V2FluxAccentBorderBrush")
            };
            dotHealth.Fill = ResolveBrush(dotKey);
            statusBanner.Background = ResolveBrush(bgKey);
            statusBanner.BorderBrush = ResolveBrush(borderKey);

            var showDisarm = status.HealthState == ClientHealthState.Error && status.KillSwitchOn;
            btnBannerDisarmKs.IsVisible = showDisarm;
            btnDisarmKs.IsVisible = showDisarm;
        }

        UpdateConnectionTimer();
    }

    private async void BtnCheckConn_Click(object? sender, EventArgs e)
    {
        if (_checkingConn || ViewModel is null)
        {
            return;
        }
        _checkingConn = true;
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
        }
    }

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
        if (meta is not null && meta.TotalBytes > 0)
        {
            var used = Math.Max(0, meta.UploadBytes) + Math.Max(0, meta.DownloadBytes);
            var pct = Math.Clamp((double)used / meta.TotalBytes * 100.0, 0, 100);
            txtSubQuotaUsed.Text = Loc.Format("V2F_QuotaUsed", used / (1024d * 1024d * 1024d));
            txtSubQuotaTotal.Text = Loc.Format("V2F_QuotaTotal", meta.TotalBytes / (1024d * 1024d * 1024d), pct);
            prgSubQuota.Value = pct;
            panelSubQuota.IsVisible = true;
        }
        else if (meta is not null && meta.ExpireUnixSeconds > 0)
        {
            panelSubQuota.IsVisible = true;
            txtSubQuotaUsed.Text = Loc.Get("V2F_Unlimited");
            txtSubQuotaTotal.Text = string.Empty;
            prgSubQuota.Value = 100;
        }
        else
        {
            panelSubQuota.IsVisible = false;
        }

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
    }

    private void UpdateConnectionTimer()
    {
        if (_connectedSince is not { } since)
        {
            txtConnTimer.Text = "00:00:00";
            return;
        }
        var elapsed = DateTimeOffset.UtcNow - since;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        txtConnTimer.Text = $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
    }

    private IBrush ResolveBrush(string resourceKey)
    {
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            return brush;
        }
        if (Application.Current?.TryFindResource(resourceKey, Application.Current.ActualThemeVariant, out var appValue) == true
            && appValue is IBrush appBrush)
        {
            return appBrush;
        }
        return Brushes.Gray;
    }
}
