using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DialogHostAvalonia;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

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
    private bool _openingRowActions;
    private bool _checkingConn;
    private Avalonia.Point? _dragStartPoint;
    private ServerCardRow? _dragSourceRow;
    private bool _dragActive;
    private Border? _dragHighlightBorder;
    private bool _lastEnableTun;
    private bool _mihomoTrafficActive;
    private int _responsiveMode = -1;
    private DateTimeOffset? _connectedSince;
    private readonly Func<Action<Config>, Task<int>> _saveSettings;
    private readonly Action<string> _reportError;
    private const int TrafficHistoryCapacity = 40;
    private readonly Queue<(long Down, long Up)> _trafficHistory = new();

    public event Action? NavigateToRulesRequested;
    public event Action<int>? NavigateToMonitorRequested;
    public event Action? NavigateToSettingsSubsRequested;
    public event Action? OpenSubscriptionWorkflowRequested;

    public V2FluxHomeView() : this(ConfigTextHandler.SaveSettingsAsync, NoticeManager.Instance.SendMessageEx)
    {
    }

    internal V2FluxHomeView(Func<Action<Config>, Task<int>> saveSettings, Action<string> reportError)
    {
        _saveSettings = saveSettings;
        _reportError = reportError;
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
            if (ViewModel is null)
            {
                return;
            }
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
        canvasTrafficChart.SizeChanged += (_, _) => RenderTrafficChart();
        SizeChanged += (_, e) => ApplyResponsiveLayout(e.NewSize.Width);
        ApplyResponsiveLayout(1280);
        btnSubPortal.Click += BtnSubPortal_Click;
        btnSubSupport.Click += BtnSubSupport_Click;
        btnResetFilters.Click += (_, _) => txtServerSearch.Text = string.Empty;
        txtServerSearch.TextChanged += (_, _) =>
        {
            if (ViewModel?.ProfilesViewModel is { } pvm && pvm.ServerFilter != txtServerSearch.Text)
            {
                pvm.ServerFilter = txtServerSearch.Text ?? string.Empty;
            }
        };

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
                NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_ProfileActionFailed"));
            }
        };

        lstServerCards.AddHandler(InputElement.PointerPressedEvent, OnServerCardPointerPressed, RoutingStrategies.Tunnel);
        lstServerCards.AddHandler(InputElement.PointerMovedEvent, OnServerCardPointerMoved, RoutingStrategies.Tunnel);
        lstServerCards.AddHandler(InputElement.PointerReleasedEvent, OnServerCardPointerReleased, RoutingStrategies.Tunnel);
        lstServerCards.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => ResetCardDrag(), RoutingStrategies.Tunnel);

        ActualThemeVariantChanged += (_, _) =>
        {
            foreach (var row in _serverRows)
            {
                row.UpdatePing(ResolveBrush);
                row.UpdateUdp(ResolveBrush);
            }
            UpdateHeroAndBanner();
            UpdateActiveServerPill();
        };

        Loc.Watch(this, () =>
        {
            UpdateHeroAndBanner();
            UpdateRoutingUi();
            UpdateSubscriptionCard();
            UpdateActiveServerPill();
            foreach (var row in _serverRows)
            {
                row.UpdatePing(ResolveBrush);
                row.UpdateUdp(ResolveBrush);
                row.UpdateSpeed();
            }
        });

        AttachedToVisualTree += (_, _) => ReloadTrafficVisibility();

        this.WhenActivated(disposables =>
        {
            new ActionDisposable(ClearRowSubscriptions).DisposeWith(disposables);
            var mainViewModel = ViewModel;
            if (mainViewModel is null)
            {
                return;
            }

            var status = StatusBarViewModel.Instance;
            var pvm = mainViewModel.ProfilesViewModel;
            var updates = new ViewUpdateScope(() => ReferenceEquals(ViewModel, mainViewModel));
            updates.DisposeWith(disposables);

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
                updates.Post(() =>
                {
                    RebuildServerCards();
                    UpdateSubscriptionCard();
                    UpdateActiveServerPill();
                });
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

            // Speed displays: prefer live Mihomo /traffic stream when managed TUN is active,
            // fall back to classic StatusBarViewModel speed displays otherwise.
            status.WhenAnyValue(x => x.SpeedProxyDisplay)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(text =>
                {
                    if (!_mihomoTrafficActive && IsRealTimeSpeedEnabled)
                    {
                        lblSpeedPrimary.Text = "PROXY";
                        txtSpeedProxy.Text = string.IsNullOrWhiteSpace(text) ? "–" : text;
                    }
                })
                .DisposeWith(disposables);
            status.WhenAnyValue(x => x.SpeedDirectDisplay)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(text =>
                {
                    if (!_mihomoTrafficActive && IsRealTimeSpeedEnabled)
                    {
                        lblSpeedSecondary.Text = "DIRECT";
                        txtSpeedDirect.Text = string.IsNullOrWhiteSpace(text) ? "–" : text;
                    }
                })
                .DisposeWith(disposables);

            _trafficSamplerScope = updates;
            ReloadTrafficVisibility();
            new ActionDisposable(() =>
            {
                _trafficSamplerScope = null;
                StopTrafficSampler();
            }).DisposeWith(disposables);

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
                => updates.Post(() =>
                {
                    RebuildServerCards();
                    UpdateSubscriptionCard();
                    UpdateActiveServerPill();
                });

            void OnSubscriptionUpdated(string? updatedSubId)
                => updates.Post(() =>
                {
                    UpdateSubscriptionCard();
                    _ = TryShowExpiryReminderAsync(updatedSubId);
                });

            mainViewModel.SubscriptionUpdated += OnSubscriptionUpdated;
            pvm.ProfileItems.CollectionChanged += OnProfilesChanged;
            new ActionDisposable(() =>
            {
                mainViewModel.SubscriptionUpdated -= OnSubscriptionUpdated;
                pvm.ProfileItems.CollectionChanged -= OnProfilesChanged;
            }).DisposeWith(disposables);

            // Connection duration timer
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            void OnTick(object? sender, EventArgs args) => UpdateConnectionTimer();
            timer.Tick += OnTick;
            timer.Start();
            new ActionDisposable(() =>
            {
                timer.Stop();
                timer.Tick -= OnTick;
            }).DisposeWith(disposables);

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

        RefreshServerCards(pvm.ProfileItems, pvm.SelectedProfile?.IndexId, showSubName,
            !string.IsNullOrEmpty(pvm.ServerFilter));
    }

    internal void RefreshServerCards(IEnumerable<ProfileItemModel> profiles, string? selectedId,
        bool showSubName, bool filtered)
    {
        _syncingSelection = true;
        try
        {
            ClearRowSubscriptions();
            _serverRows.Clear();
            var updates = new ViewUpdateScope();
            _rowSubscriptions.Add(updates);
            foreach (var profile in profiles)
            {
                var cardRow = new ServerCardRow(profile, showSubName, ResolveBrush);
                _serverRows.Add(cardRow);

                void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
                {
                    var speed = args.PropertyName == nameof(ProfileItemModel.SpeedVal);
                    var udp = args.PropertyName == nameof(ProfileItemModel.UdpDelay);
                    if (!speed && !udp && args.PropertyName is not (nameof(ProfileItemModel.Delay)
                        or nameof(ProfileItemModel.DelayVal) or nameof(ProfileItemModel.IsActive)))
                    {
                        return;
                    }

                    updates.Post(() =>
                    {
                        if (speed)
                        {
                            cardRow.UpdateSpeed();
                            return;
                        }
                        if (udp)
                        {
                            cardRow.UpdateUdp(ResolveBrush);
                            return;
                        }
                        cardRow.UpdatePing(ResolveBrush);
                        if (cardRow.IsActive || ReferenceEquals(lstServerCards.SelectedItem, cardRow))
                        {
                            UpdateActiveServerPill();
                        }
                    });
                }

                profile.PropertyChanged += OnProfileChanged;
                _rowSubscriptions.Add(new ActionDisposable(() => profile.PropertyChanged -= OnProfileChanged));
            }
            txtServerCount.Text = _serverRows.Count.ToString();
            panelServerEmpty.IsVisible = _serverRows.Count == 0;
            lstServerCards.IsVisible = _serverRows.Count > 0;

            var showHeroEmpty = _serverRows.Count == 0 && !filtered;
            panelHeroEmpty.IsVisible = showHeroEmpty;
            heroPowerZone.IsVisible = !showHeroEmpty;

            if (!string.IsNullOrEmpty(selectedId))
            {
                lstServerCards.SelectedItem = _serverRows.FirstOrDefault(r => r.Profile.IndexId == selectedId);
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
        if (_openingRowActions || ViewModel is null || (sender as Button)?.DataContext is not ServerCardRow row)
        {
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        _openingRowActions = true;
        try
        {
            var dialog = new V2FluxServerActionsWindow(row.Profile, ViewModel.ProfilesViewModel);
            await dialog.ShowDialog(owner);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxHomeView.BtnRowActions", ex);
        }
        finally
        {
            _openingRowActions = false;
        }
    }

    private void OnServerCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ResetCardDrag();
        if (!_config.UiItem.EnableDragDropSort || !e.GetCurrentPoint(lstServerCards).Properties.IsLeftButtonPressed)
        {
            return;
        }
        if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }
        var item = source.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not ServerCardRow row)
        {
            return;
        }
        _dragStartPoint = e.GetPosition(lstServerCards);
        _dragSourceRow = row;
    }

    private void OnServerCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragSourceRow is null || _dragStartPoint is not { } start)
        {
            return;
        }
        if (!e.GetCurrentPoint(lstServerCards).Properties.IsLeftButtonPressed)
        {
            ResetCardDrag();
            return;
        }

        var pos = e.GetPosition(lstServerCards);
        if (!_dragActive)
        {
            if (Math.Abs(pos.Y - start.Y) < 8)
            {
                return;
            }
            _dragActive = true;
        }

        var hit = lstServerCards.InputHitTest(pos) as Visual;
        var targetItem = hit?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        var border = targetItem?.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("v2f-srv-row"));
        if (!ReferenceEquals(_dragHighlightBorder, border))
        {
            ClearDragHighlight();
            if (border is not null && !ReferenceEquals(targetItem?.DataContext, _dragSourceRow))
            {
                _dragHighlightBorder = border;
                _dragHighlightBorder.BorderBrush = ResolveBrush("V2FluxAccentBrush");
            }
        }
    }

    private async void OnServerCardPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var sourceRow = _dragSourceRow;
        var wasDragging = _dragActive;
        var pos = e.GetPosition(lstServerCards);
        ResetCardDrag();

        if (!wasDragging || sourceRow is null || ViewModel is null || !_config.UiItem.EnableDragDropSort)
        {
            return;
        }

        var hit = lstServerCards.InputHitTest(pos) as Visual;
        var targetItem = hit?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (targetItem?.DataContext is not ServerCardRow targetRow || ReferenceEquals(targetRow, sourceRow))
        {
            return;
        }

        var sourceIndex = _serverRows.IndexOf(sourceRow);
        if (sourceIndex < 0)
        {
            return;
        }

        try
        {
            await ViewModel.ProfilesViewModel.MoveServerTo(sourceIndex, targetRow.Profile);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxHomeView.DragDropSort", ex);
        }
    }

    private void ClearDragHighlight()
    {
        if (_dragHighlightBorder is not null)
        {
            _dragHighlightBorder.ClearValue(Border.BorderBrushProperty);
            _dragHighlightBorder = null;
        }
    }

    private void ResetCardDrag()
    {
        ClearDragHighlight();
        _dragStartPoint = null;
        _dragSourceRow = null;
        _dragActive = false;
    }

    private void BtnVpnPower_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingOrb)
        {
            return;
        }
        var target = btnVpnPower.IsChecked == true;
        if (StatusBarViewModel.Instance.EnableTun != target)
        {
            StatusBarViewModel.Instance.EnableTun = target;
        }
    }

    private void TglKillSwitch_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (_updatingKillSwitch)
        {
            return;
        }
        var target = tglKillSwitch.IsChecked == true;
        if (target == StatusBarViewModel.Instance.KillSwitchOn)
        {
            return;
        }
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
            btnBannerDisarmKs.IsEnabled = true;
            btnDisarmKs.IsEnabled = true;
        }
    }

}
