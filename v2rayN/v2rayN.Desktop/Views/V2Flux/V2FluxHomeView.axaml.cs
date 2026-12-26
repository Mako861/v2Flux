using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Media;
using Avalonia.Threading;
using DialogHostAvalonia;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

public sealed class ServerCardRow : INotifyPropertyChanged
{
    public ProfileItemModel Profile { get; }
    public string? CountryCode { get; }
    public IImage? FlagImage { get; }
    public bool HasFlagImage => FlagImage is not null;
    public string Title { get; }
    public string Subtitle { get; }
    public bool HasSubtitle => Subtitle.Length > 0;
    public bool IsActive => Profile.IsActive;
    public string PingText { get; private set; } = "–";
    public bool HasPingDot { get; private set; }
    public IBrush PingDotBrush { get; private set; } = Brushes.Gray;
    public IBrush PingBgBrush { get; private set; } = Brushes.Transparent;
    public IBrush PingBorderBrush { get; private set; } = Brushes.Gray;
    public IBrush PingFgBrush { get; private set; } = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ServerCardRow(ProfileItemModel profile, bool showSubName, Func<string, IBrush> brushResolver)
    {
        Profile = profile;
        var remark = profile.Remarks ?? string.Empty;
        CountryCode = V2FluxDisplayHelpers.ExtractCountryCode(remark);
        FlagImage = V2FluxFlagHelper.GetFlag(CountryCode);
        var cleanRemark = V2FluxDisplayHelpers.StripLeadingFlag(remark);
        Title = string.IsNullOrWhiteSpace(cleanRemark) ? (profile.Address ?? "Профиль") : cleanRemark;

        var parts = new List<string>();
        if (profile.ConfigType != EConfigType.Custom)
        {
            parts.Add(profile.ConfigType.ToString());
        }
        if (showSubName && !string.IsNullOrWhiteSpace(profile.SubRemarks))
        {
            parts.Add(profile.SubRemarks);
        }
        Subtitle = string.Join(" · ", parts);

        UpdatePing(brushResolver);
    }

    public void UpdatePing(Func<string, IBrush> brushResolver)
    {
        var delay = Profile.Delay;
        if (delay > 0)
        {
            HasPingDot = true;
            PingText = $"{delay} мс";
            if (delay < 120)
            {
                PingDotBrush = brushResolver("V2FluxSuccessBrush");
                PingBgBrush = brushResolver("V2FluxSuccessSoftBrush");
                PingBorderBrush = brushResolver("V2FluxSuccessBrush");
                PingFgBrush = brushResolver("V2FluxSuccessBrush");
            }
            else if (delay < 300)
            {
                PingDotBrush = brushResolver("V2FluxWarningBrush");
                PingBgBrush = brushResolver("V2FluxWarningSoftBrush");
                PingBorderBrush = brushResolver("V2FluxWarningBrush");
                PingFgBrush = brushResolver("V2FluxWarningBrush");
            }
            else
            {
                PingDotBrush = brushResolver("V2FluxDangerBrush");
                PingBgBrush = brushResolver("V2FluxDangerBgBrush");
                PingBorderBrush = brushResolver("V2FluxDangerBrush");
                PingFgBrush = brushResolver("V2FluxDangerBrush");
            }
        }
        else if (delay < 0)
        {
            HasPingDot = false;
            PingText = "Таймаут";
            PingDotBrush = brushResolver("V2FluxDangerBrush");
            PingBgBrush = brushResolver("V2FluxDangerBgBrush");
            PingBorderBrush = brushResolver("V2FluxDangerBrush");
            PingFgBrush = brushResolver("V2FluxDangerBrush");
        }
        else
        {
            HasPingDot = false;
            PingText = string.IsNullOrWhiteSpace(Profile.DelayVal) ? "–" : Profile.DelayVal;
            PingDotBrush = brushResolver("V2FluxMutedBrush");
            PingBgBrush = brushResolver("V2FluxSurfaceSubtleBrush");
            PingBorderBrush = brushResolver("V2FluxBorderBrush");
            PingFgBrush = brushResolver("V2FluxMutedBrush");
        }

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasPingDot)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingDotBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingBgBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingBorderBrush)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PingFgBrush)));
    }
}

public partial class V2FluxHomeView : ReactiveUserControl<MainWindowViewModel>
{
    private readonly Config _config;
    private readonly ObservableCollection<ServerCardRow> _serverRows = [];
    private readonly List<IDisposable> _rowSubscriptions = [];
    private bool _updatingOrb;
    private bool _updatingKillSwitch;
    private bool _updatingRoutingCombo;
    private bool _updatingSubCombo;
    private bool _syncingSelection;
    private bool _lastEnableTun;
    private DateTimeOffset? _connectedSince;
    private DispatcherTimer? _connTimer;

    public event Action? NavigateToRulesRequested;
    public event Action<int>? NavigateToMonitorRequested;
    public event Action? NavigateToSettingsSubsRequested;
    public event Action? OpenSubscriptionWorkflowRequested;

    private sealed class TimerStopDisposable(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    public V2FluxHomeView()
    {
        InitializeComponent();
        _config = ConfigTextHandler.Config;
        _config.V2FluxItem ??= new();

        lstServerCards.ItemsSource = _serverRows;
        ApplyTrafficVisibility(_config.V2FluxItem.HideHomeTraffic);

        if (!Utils.IsWindows())
        {
            flyAddViaScan.IsVisible = false;
        }

        btnVpnPower.IsCheckedChanged += BtnVpnPower_IsCheckedChanged;
        tglKillSwitch.IsCheckedChanged += TglKillSwitch_IsCheckedChanged;
        btnBannerDisarmKs.Click += BtnDisarmKs_Click;
        btnDisarmKs.Click += BtnDisarmKs_Click;
        btnCheckConn.Click += BtnCheckConn_Click;
        pillActiveServer.Tapped += BtnCheckConn_Click;
        btnRouteRules.Click += async (_, _) => await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("rule");
        btnRouteGlobal.Click += async (_, _) => await StatusBarViewModel.Instance.SetV2FluxRoutingModeAsync("global");
        btnGoRules.Click += (_, _) => NavigateToRulesRequested?.Invoke();
        btnManageSubs.Click += (_, _) => NavigateToSettingsSubsRequested?.Invoke();
        btnHeroEmptyAdd.Click += (_, _) => NavigateToSettingsSubsRequested?.Invoke();
        btnServerListMenu.Click += async (_, _) =>
        {
            if (ViewModel is null) return;
            var dlg = new V2FluxServerListActionsWindow(
                ViewModel,
                onOpenWorkflow: () => OpenSubscriptionWorkflowRequested?.Invoke(),
                onOpenSubSettings: () => NavigateToSettingsSubsRequested?.Invoke());
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await dlg.ShowDialog(owner);
            }
            else
            {
                dlg.Show();
            }
        };
        btnHideTraffic.Click += async (_, _) => await SetTrafficHiddenAsync(true);
        btnShowTraffic.Click += async (_, _) => await SetTrafficHiddenAsync(false);
        btnSubPortal.Click += BtnSubPortal_Click;
        btnSubSupport.Click += BtnSubSupport_Click;
        btnResetFilters.Click += (_, _) => txtServerSearch.Text = string.Empty;

        btnQuickLogs.Click += (_, _) => NavigateToMonitorRequested?.Invoke(0);
        btnQuickConns.Click += (_, _) => NavigateToMonitorRequested?.Invoke(1);
        btnQuickProxies.Click += (_, _) => NavigateToMonitorRequested?.Invoke(2);
        btnColLogs.Click += (_, _) => NavigateToMonitorRequested?.Invoke(0);
        btnColConns.Click += (_, _) => NavigateToMonitorRequested?.Invoke(1);
        btnColProxies.Click += (_, _) => NavigateToMonitorRequested?.Invoke(2);

        cmbRouting.SelectionChanged += (_, _) =>
        {
            if (_updatingRoutingCombo || cmbRouting.SelectedItem is not RoutingItem item)
            {
                return;
            }
            if (!ReferenceEquals(StatusBarViewModel.Instance.SelectedRouting, item))
            {
                StatusBarViewModel.Instance.SelectedRouting = item;
            }
        };

        cmbSubFilter.SelectionChanged += (_, _) =>
        {
            if (_updatingSubCombo || ViewModel is null || cmbSubFilter.SelectedItem is not SubItem item)
            {
                return;
            }
            if (!ReferenceEquals(ViewModel.ProfilesViewModel.SelectedSub, item))
            {
                ViewModel.ProfilesViewModel.SelectedSub = item;
            }
        };

        lstServerCards.SelectionChanged += async (_, _) =>
        {
            if (_syncingSelection || ViewModel is null)
            {
                return;
            }
            if (lstServerCards.SelectedItem is ServerCardRow row)
            {
                ViewModel.ProfilesViewModel.SelectedProfile = row.Profile;
                ViewModel.ProfilesViewModel.SelectedProfiles = [row.Profile];
                if (!_config.UiItem.DoubleClick2Activate)
                {
                    await ViewModel.ProfilesViewModel.SetDefaultServer(row.Profile.IndexId);
                }
            }
        };

        lstServerCards.DoubleTapped += async (_, _) =>
        {
            if (ViewModel is null || lstServerCards.SelectedItem is not ServerCardRow row)
            {
                return;
            }
            try
            {
                if (_config.UiItem.DoubleClick2Activate)
                {
                    await ViewModel.ProfilesViewModel.SetDefaultServer(row.Profile.IndexId);
                }
                else
                {
                    await ViewModel.ProfilesViewModel.EditServerAsync();
                }
            }
            catch (Exception ex)
            {
                Logging.SaveLog("V2FluxHomeView", ex);
                NoticeManager.Instance.SendMessageEx("Не удалось выполнить действие с профилем.");
            }
        };

        ActualThemeVariantChanged += (_, _) =>
        {
            foreach (var row in _serverRows)
            {
                row.UpdatePing(ResolveBrush);
            }
            UpdateHeroAndBanner();
            UpdateActiveServerPill();
        };

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null)
            {
                return;
            }

            var status = StatusBarViewModel.Instance;
            var pvm = ViewModel.ProfilesViewModel;

            // Add profile flyout commands (all 19 protocols/sources)
            this.BindCommand(ViewModel, vm => vm.AddServerViaClipboardCmd, v => v.flyAddViaClipboard).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaScanCmd, v => v.flyAddViaScan).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddServerViaImageCmd, v => v.flyAddViaImage).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCustomServerCmd, v => v.flyAddCustom).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddPolicyGroupServerCmd, v => v.flyAddPolicyGroup).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddProxyChainServerCmd, v => v.flyAddProxyChain).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddCustomOutboundServerCmd, v => v.flyAddCustomOutbound).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddVlessServerCmd, v => v.flyAddVless).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddVmessServerCmd, v => v.flyAddVmess).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddShadowsocksServerCmd, v => v.flyAddShadowsocks).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddTrojanServerCmd, v => v.flyAddTrojan).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddHysteria2ServerCmd, v => v.flyAddHysteria2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddTuicServerCmd, v => v.flyAddTuic).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddWireguardServerCmd, v => v.flyAddWireguard).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddAnytlsServerCmd, v => v.flyAddAnytls).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddNaiveServerCmd, v => v.flyAddNaive).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddMasqueServerCmd, v => v.flyAddMasque).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddSocksServerCmd, v => v.flyAddSocks).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.AddHttpServerCmd, v => v.flyAddHttp).DisposeWith(disposables);

            // Subscription & List operations commands
            this.BindCommand(ViewModel, vm => vm.SubGroupUpdateCmd, v => v.btnUpdateSub).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubGroupUpdateViaProxyCmd, v => v.btnUpdateSubProxy).DisposeWith(disposables);

            btnPingAll.Click += (_, _) => _ = pvm.FastRealPingCmd.Execute().Subscribe(_ => { });
            btnCancelSpeedtest.Click += (_, _) => _ = pvm.CancelSpeedtestCmd.Execute().Subscribe(_ => { });

            // Search filter sync
            txtServerSearch.TextChanged += (_, _) =>
            {
                if (pvm.ServerFilter != txtServerSearch.Text)
                {
                    pvm.ServerFilter = txtServerSearch.Text ?? string.Empty;
                }
            };

            // CRITICAL: Register ALL 7 ProfilesViewModel Interaction handlers directly here
            // (since V2FluxHomeView replaces the legacy ProfilesView DataGrid on the Home screen).
            pvm.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.ShowYesNo(interaction.Input);
                interaction.SetOutput(result == ButtonResult.Yes);
            }).DisposeWith(disposables);

            pvm.SaveFileDialogInteraction.RegisterHandler(async interaction =>
            {
                var fileName = await UI.SaveFileDialog("");
                if (fileName.IsNullOrEmpty())
                {
                    interaction.SetOutput(false);
                    return;
                }
                await pvm.Export2ClientConfigResult(fileName, interaction.Input);
                interaction.SetOutput(true);
            }).DisposeWith(disposables);

            pvm.SetClipboardDataInteraction.RegisterHandler(async interaction =>
            {
                await AvaUtils.SetClipboardData(this, interaction.Input);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            pvm.ProfilesFocusInteraction.RegisterHandler(interaction =>
            {
                lstServerCards.Focus();
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            pvm.ShareServerInteraction.RegisterHandler(async interaction =>
            {
                if (!interaction.Input.IsNullOrEmpty())
                {
                    await DialogHost.Show(new V2FluxQrcodeView(interaction.Input));
                }
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            pvm.DispatcherRefreshServersBizInteraction.RegisterHandler(interaction =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    RebuildServerCards();
                    UpdateSubscriptionCard();
                    UpdateActiveServerPill();
                }, DispatcherPriority.Default);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            pvm.AdjustMainLvColWidthInteraction.RegisterHandler(interaction =>
            {
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);

            // Routing ComboBox (classic v2RayN mode)
            status.WhenAnyValue(x => x.SelectedRouting)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(item =>
                {
                    _updatingRoutingCombo = true;
                    try { cmbRouting.SelectedItem = item; }
                    finally { _updatingRoutingCombo = false; }
                })
                .DisposeWith(disposables);

            // Speed displays
            status.WhenAnyValue(x => x.SpeedProxyDisplay)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(text => txtSpeedProxy.Text = string.IsNullOrWhiteSpace(text) ? "–" : text)
                .DisposeWith(disposables);
            status.WhenAnyValue(x => x.SpeedDirectDisplay)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(text => txtSpeedDirect.Text = string.IsNullOrWhiteSpace(text) ? "–" : text)
                .DisposeWith(disposables);

            // Expiry reminder on VPN start
            _lastEnableTun = status.EnableTun;
            status.WhenAnyValue(x => x.EnableTun)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(enabled =>
                {
                    if (!_lastEnableTun && enabled)
                    {
                        _ = TryShowExpiryReminderAsync();
                    }
                    _lastEnableTun = enabled;
                })
                .DisposeWith(disposables);

            // Orb + Banner + Kill Switch
            status.WhenAnyValue(
                    x => x.EnableTun,
                    x => x.HealthState,
                    x => x.HealthTitle,
                    x => x.HealthDetail,
                    x => x.IsHealthBusy,
                    x => x.HealthBusyDetail,
                    x => x.KillSwitchOn)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => UpdateHeroAndBanner())
                .DisposeWith(disposables);

            status.WhenAnyValue(x => x.RunningServerDisplay)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    UpdateActiveServerPill();
                    UpdateHeroAndBanner();
                })
                .DisposeWith(disposables);

            status.WhenAnyValue(x => x.IsV2FluxRoutingMode, x => x.IsV2FluxGlobalMode)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ => UpdateRoutingUi())
                .DisposeWith(disposables);

            pvm.WhenAnyValue(x => x.SelectedSub)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(sub =>
                {
                    _updatingSubCombo = true;
                    try { cmbSubFilter.SelectedItem = sub; }
                    finally { _updatingSubCombo = false; }
                    RebuildServerCards();
                    UpdateSubscriptionCard();
                })
                .DisposeWith(disposables);

            pvm.WhenAnyValue(x => x.SelectedProfile)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    UpdateActiveServerPill();
                    UpdateHeroAndBanner();
                })
                .DisposeWith(disposables);

            void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
                => Dispatcher.UIThread.Post(() =>
                {
                    RebuildServerCards();
                    UpdateSubscriptionCard();
                    UpdateActiveServerPill();
                });

            void OnSubscriptionUpdated(string? updatedSubId)
                => Dispatcher.UIThread.Post(() =>
                {
                    UpdateSubscriptionCard();
                    _ = TryShowExpiryReminderAsync(updatedSubId);
                });

            ViewModel.SubscriptionUpdated += OnSubscriptionUpdated;
            pvm.ProfileItems.CollectionChanged += OnProfilesChanged;
            new ActionDisposable(() =>
            {
                ViewModel.SubscriptionUpdated -= OnSubscriptionUpdated;
                pvm.ProfileItems.CollectionChanged -= OnProfilesChanged;
                ClearRowSubscriptions();
            }).DisposeWith(disposables);

            // Connection duration timer
            _connTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _connTimer.Tick += (_, _) => UpdateConnectionTimer();
            _connTimer.Start();
            new TimerStopDisposable(_connTimer).DisposeWith(disposables);

            RebuildServerCards();
            UpdateHeroAndBanner();
            UpdateActiveServerPill();
            UpdateRoutingUi();
            UpdateSubscriptionCard();
            UpdateConnectionTimer();
        });
    }

    private void ClearRowSubscriptions()
    {
        foreach (var sub in _rowSubscriptions)
        {
            sub.Dispose();
        }
        _rowSubscriptions.Clear();
    }

    private void RebuildServerCards()
    {
        if (ViewModel is null)
        {
            return;
        }

        var pvm = ViewModel.ProfilesViewModel;
        var selectedSub = pvm.SelectedSub;
        var showSubName = selectedSub is null || string.IsNullOrEmpty(selectedSub.Id);

        _syncingSelection = true;
        try
        {
            ClearRowSubscriptions();
            _serverRows.Clear();
            foreach (var profile in pvm.ProfileItems)
            {
                var cardRow = new ServerCardRow(profile, showSubName, ResolveBrush);
                _serverRows.Add(cardRow);

                void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
                {
                    if (args.PropertyName is nameof(ProfileItemModel.Delay)
                        or nameof(ProfileItemModel.DelayVal)
                        or nameof(ProfileItemModel.IsActive))
                    {
                        Dispatcher.UIThread.Post(() =>
                        {
                            cardRow.UpdatePing(ResolveBrush);
                            if (cardRow.IsActive || ReferenceEquals(pvm.SelectedProfile, profile))
                            {
                                UpdateActiveServerPill();
                            }
                        });
                    }
                }

                profile.PropertyChanged += OnProfileChanged;
                _rowSubscriptions.Add(new ActionDisposable(() => profile.PropertyChanged -= OnProfileChanged));
            }
            txtServerCount.Text = _serverRows.Count.ToString();
            panelServerEmpty.IsVisible = _serverRows.Count == 0;
            lstServerCards.IsVisible = _serverRows.Count > 0;

            var showHeroEmpty = pvm.ProfileItems.Count == 0 && string.IsNullOrEmpty(pvm.ServerFilter);
            panelHeroEmpty.IsVisible = showHeroEmpty;
            heroPowerZone.IsVisible = !showHeroEmpty;

            var selId = pvm.SelectedProfile?.IndexId;
            if (!string.IsNullOrEmpty(selId))
            {
                lstServerCards.SelectedItem = _serverRows.FirstOrDefault(r => r.Profile.IndexId == selId);
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    private async void BtnRowActions_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is null || (sender as Button)?.DataContext is not ServerCardRow row)
        {
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var dialog = new V2FluxServerActionsWindow(row.Profile, ViewModel.ProfilesViewModel);
        await dialog.ShowDialog(owner);
    }

    private void BtnVpnPower_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingOrb) return;
        var target = btnVpnPower.IsChecked == true;
        if (StatusBarViewModel.Instance.EnableTun != target)
        {
            StatusBarViewModel.Instance.EnableTun = target;
        }
    }

    private void TglKillSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingKillSwitch) return;
        var target = tglKillSwitch.IsChecked == true;
        if (target == StatusBarViewModel.Instance.KillSwitchOn) return;
        _ = StatusBarViewModel.Instance.ToggleKillSwitchCmd.Execute()
            .Subscribe(_ => Dispatcher.UIThread.Post(UpdateHeroAndBanner));
    }

    private async void BtnDisarmKs_Click(object? sender, RoutedEventArgs e)
    {
        btnBannerDisarmKs.IsEnabled = false;
        btnDisarmKs.IsEnabled = false;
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
            btnBannerDisarmKs.IsEnabled = true;
            btnDisarmKs.IsEnabled = true;
        }
    }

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
        if (sub is null || string.IsNullOrWhiteSpace(sub.Id)) return null;
        return _config.V2FluxItem?.SubMetadata?.TryGetValue(sub.Id, out var meta) == true ? meta : null;
    }

    private async Task TryShowExpiryReminderAsync(string? targetSubId = null)
    {
        try
        {
            if (ViewModel is null) return;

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
                if (meta is null || meta.ExpireUnixSeconds <= 0) continue;

                _config.V2FluxItem.ExpiryReminderShownBucket.TryGetValue(sub.Id, out var lastBucket);
                var notice = SubscriptionExpiryReminder.Evaluate(
                    meta.ExpireUnixSeconds,
                    DateTimeOffset.UtcNow,
                    lastBucket,
                    sub.Remarks,
                    meta.Announce ?? sub.Memo,
                    meta.WebPageUrl ?? sub.MoreUrl,
                    meta.SupportUrl);
                if (notice is null) continue;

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

    private async Task SetTrafficHiddenAsync(bool hide)
    {
        _config.V2FluxItem ??= new();
        _config.V2FluxItem.HideHomeTraffic = hide;
        ApplyTrafficVisibility(hide);
        await ConfigTextHandler.SaveConfig();
    }

    public void ReloadTrafficVisibility()
    {
        ApplyTrafficVisibility(_config.V2FluxItem?.HideHomeTraffic == true);
    }

    private void ApplyTrafficVisibility(bool hidden)
    {
        cardTrafficExpanded.IsVisible = !hidden;
        cardTrafficCollapsed.IsVisible = hidden;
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
            ? "Включён. При сбое ядер или TUN прямой выход трафика блокируется."
            : "Выключен. Сейчас при сбое в работе VPN трафик пойдёт через обычную сеть.";

        var isConnected = status.EnableTun && status.HealthState == ClientHealthState.Success && !status.IsHealthBusy;
        if (isConnected)
        {
            _connectedSince ??= DateTimeOffset.UtcNow;
            txtOrbLabel.Text = "ВКЛЮЧЁН";
            txtOrbSub.Text = "Нажмите для выкл.";
            icoVpnPower.Foreground = ResolveBrush("V2FluxSuccessBrush");
        }
        else if (status.IsHealthBusy || (status.EnableTun && status.HealthState == ClientHealthState.Info))
        {
            _connectedSince = null;
            txtOrbLabel.Text = "ПОДКЛЮЧЕНИЕ…";
            txtOrbSub.Text = "Подождите";
            icoVpnPower.Foreground = ResolveBrush("V2FluxAccentBrush");
        }
        else
        {
            _connectedSince = null;
            txtOrbLabel.Text = "ВЫКЛЮЧЕН";
            txtOrbSub.Text = "Нажмите для вкл.";
            icoVpnPower.Foreground = ResolveBrush("V2FluxTextStrongBrush");
        }

        if (status.IsHealthBusy)
        {
            txtHealthTitle.Text = "Применяем изменения…";
            txtHealthDetail.Text = string.IsNullOrWhiteSpace(status.HealthBusyDetail)
                ? "Подождите, настраиваем соединение."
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
                txtHealthTitle.Text = $"Выбран: {selected.Remarks}";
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
        if (ViewModel is null) return;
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
            txtActiveServerName.Text = "Нет активного профиля";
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
            txtActivePing.Text = $"{activeProfile.Delay} мс";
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
                ? "Весь трафик идёт через VPN, кроме системных исключений и правил Global."
                : "Через VPN идёт только трафик по правилам подписки и вашим правилам.")
            : "Используется классический набор правил маршрутизации v2RayN.";

        btnRouteRules.Classes.Set("active", status.IsV2FluxRoutingMode && !status.IsV2FluxGlobalMode);
        btnRouteGlobal.Classes.Set("active", status.IsV2FluxRoutingMode && status.IsV2FluxGlobalMode);
    }

    private void UpdateSubscriptionCard()
    {
        if (ViewModel is null) return;
        var sub = ViewModel.ProfilesViewModel.SelectedSub;

        txtSubTitle.Text = sub is null || string.IsNullOrWhiteSpace(sub.Remarks) ? "Все подписки" : sub.Remarks;
        var isManaged = sub?.IsV2FluxManaged == true;
        txtSubMode.Text = sub is null ? "Все" : isManaged ? "v2Flux" : "v2RayN";

        if (sub is not null && sub.UpdateTime > 0)
        {
            try
            {
                var dt = DateTimeOffset.FromUnixTimeSeconds(sub.UpdateTime).ToLocalTime();
                var diff = DateTimeOffset.Now - dt;
                txtSubUpdatedAt.Text = diff.TotalMinutes < 1
                    ? "Обновлено: только что"
                    : diff.TotalHours < 1
                        ? $"Обновлено: {(int)diff.TotalMinutes} мин назад"
                        : $"Обновлено: {dt:dd.MM.yyyy HH:mm}";
            }
            catch { txtSubUpdatedAt.Text = "Обновлено: –"; }
        }
        else
        {
            txtSubUpdatedAt.Text = "Обновлено: –";
        }

        var meta = GetSubMetadata(sub);
        if (meta is not null && meta.TotalBytes > 0)
        {
            var used = Math.Max(0, meta.UploadBytes) + Math.Max(0, meta.DownloadBytes);
            var pct = Math.Clamp((double)used / meta.TotalBytes * 100.0, 0, 100);
            txtSubQuotaUsed.Text = $"{used / (1024d * 1024d * 1024d):0.#} ГБ";
            txtSubQuotaTotal.Text = $"из {meta.TotalBytes / (1024d * 1024d * 1024d):0.#} ГБ ({pct:0}%)";
            prgSubQuota.Value = pct;
            panelSubQuota.IsVisible = true;
        }
        else if (meta is not null && meta.ExpireUnixSeconds > 0)
        {
            panelSubQuota.IsVisible = true;
            txtSubQuotaUsed.Text = "Безлимит";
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
                txtSubDaysLeft.Text = daysLeft > 0 ? $"Осталось {daysLeft} дн." : "Истекла";
                txtSubExpire.Text = exp.ToString("dd.MM.yyyy");
            }
            catch
            {
                txtSubDaysLeft.Text = "Срок действия";
                txtSubExpire.Text = "–";
            }
        }
        else
        {
            txtSubDaysLeft.Text = "Срок действия";
            txtSubExpire.Text = "Бессрочно";
        }

        var intervalHours = sub?.AutoUpdateInterval ?? 0;
        txtSubAutoUpdate.Text = intervalHours > 0
            ? (intervalHours >= 60 ? $"Каждые {Math.Max(1, intervalHours / 60)} ч" : $"Каждые {intervalHours} мин")
            : "Вручную";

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
