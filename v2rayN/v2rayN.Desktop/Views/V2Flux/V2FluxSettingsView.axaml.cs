using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

public sealed class SettingsSubRow
{
    public SubItem Sub { get; }
    public string Title => string.IsNullOrWhiteSpace(Sub.Remarks) ? "Без названия" : Sub.Remarks;
    public string ModeLabel => ManagedProfilePolicy.IsManagedSubscription(Sub)
        ? "v2Flux"
        : string.IsNullOrWhiteSpace(Sub.UserAgent) || Sub.UserAgent.StartsWith("v2rayN", StringComparison.OrdinalIgnoreCase)
            ? "v2RayN"
            : "Свой";
    public string Subtitle
    {
        get
        {
            var url = string.IsNullOrWhiteSpace(Sub.Url) ? "—" : Sub.Url;
            var ua = string.IsNullOrWhiteSpace(Sub.UserAgent) ? "авто" : Sub.UserAgent;
            var hours = Sub.AutoUpdateInterval > 0 ? $" · автообновление каждые {Sub.AutoUpdateInterval} ч" : string.Empty;
            return $"{url}{hours} · UA: {ua}";
        }
    }

    public SettingsSubRow(SubItem sub) => Sub = sub;
}

public sealed class CoreTypeRow
{
    public EConfigType ConfigType { get; }
    public string Label => ConfigType.ToString();
    public string[] Options { get; }
    public string SelectedCore { get; set; }

    public CoreTypeRow(EConfigType configType, string selectedCore, string[] options)
    {
        ConfigType = configType;
        SelectedCore = selectedCore;
        Options = options;
    }
}

public partial class V2FluxSettingsView : ReactiveUserControl<MainWindowViewModel>
{
    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }

    private sealed record IntChoiceItem(int Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly string[] TunStacks = ["system", "gvisor", "mixed"];
    private static readonly int[] TunMtus = [1500, 1420, 9000];
    private static readonly string[] TunIcmpModes = ["reply", "direct", "drop", ""];
    private static readonly string[] LogLevels = ["debug", "info", "warning", "error", "none"];
    private static readonly string[] CoreOptions = [nameof(ECoreType.Xray), nameof(ECoreType.sing_box), nameof(ECoreType.mihomo)];
    private static readonly EConfigType[] ConfigurableConfigTypes =
    [
        EConfigType.VMess, EConfigType.Custom, EConfigType.Shadowsocks,
        EConfigType.SOCKS, EConfigType.VLESS, EConfigType.Trojan,
        EConfigType.Hysteria2, EConfigType.WireGuard, EConfigType.MASQUE
    ];

    private static readonly IntChoiceItem[] FontSizes =
    [
        new(0, "По умолчанию"),
        new(12, "12"),
        new(13, "13"),
        new(14, "14"),
        new(15, "15"),
        new(16, "16"),
    ];

    private readonly Config _config;
    private readonly ObservableCollection<SettingsSubRow> _subRows = [];
    private readonly ObservableCollection<CoreTypeRow> _coreTypeRows = [];
    private string _selectedDefaultSubMode = "v2flux";
    private bool _syncingKs;

    public event Action? OpenBackupAndRestoreRequested;
    public event Action? OpenSubscriptionWorkflowRequested;
    public event Action? OpenUwpLoopbackRequested;
    public event Action? OpenFullConfigTemplateRequested;
    public event Action? NavigateUpdatesRequested;
    public event Action? RunVpnDiagnosticsRequested;
    public event Action? TrafficVisibilityChanged;

    public V2FluxSettingsView()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;
        _config.V2FluxItem ??= new();
        _config.TunModeItem ??= new();
        _config.SpeedTestItem ??= new();

        themeHost.Content = new ThemeSettingView();
        lstSettingsSubs.ItemsSource = _subRows;
        lstCoreTypes.ItemsSource = _coreTypeRows;

        cmbLanguage.ItemsSource = Global.LanguageOptions;
        cmbFontSize.ItemsSource = FontSizes;
        cmbTunStack.ItemsSource = TunStacks;
        cmbTunMtu.ItemsSource = TunMtus;
        cmbTunIcmp.ItemsSource = TunIcmpModes;
        cmbLogLevel.ItemsSource = LogLevels;
        cmbDefFingerprint.ItemsSource = Global.Fingerprints;
        cmbDefUserAgent.ItemsSource = Global.UserAgent;

        // VPN Diagnostics is currently hidden until reworked.
        rowVpnDiag.IsVisible = false;
        if (!Utils.IsWindows())
        {
            rowHotkeys.IsVisible = false;
            rowRebootAdmin.IsVisible = false;
            rowUwpLoopback.IsVisible = false;
        }

        btnTabSubs.Click += (_, _) => SelectCategory(0);
        btnTabV2Flux.Click += (_, _) => SelectCategory(1);
        btnTabApp.Click += (_, _) => SelectCategory(2);
        btnTabSystem.Click += (_, _) => SelectCategory(3);
        btnTabTun.Click += (_, _) => SelectCategory(4);
        btnTabCore.Click += (_, _) => SelectCategory(5);
        btnTabDns.Click += (_, _) => SelectCategory(6);
        btnTabSpeed.Click += (_, _) => SelectCategory(7);
        btnTabCores.Click += (_, _) => SelectCategory(8);

        btnModeV2Flux.Click += (_, _) => SetDefaultSubMode("v2flux");
        btnModeV2RayN.Click += (_, _) => SetDefaultSubMode("v2rayn");
        btnModeAsk.Click += (_, _) => SetDefaultSubMode("ask");

        btnAddSubInline.Click += async (_, _) => await AddOrEditSubAsync(null);
        btnBackupAndRestore.Click += (_, _) => OpenBackupAndRestoreRequested?.Invoke();
        btnSubWorkflow.Click += (_, _) => OpenSubscriptionWorkflowRequested?.Invoke();
        btnUwpLoopback.Click += (_, _) => OpenUwpLoopbackRequested?.Invoke();
        btnFullTemplate.Click += (_, _) => OpenFullConfigTemplateRequested?.Invoke();
        btnSysUpdates.Click += (_, _) => NavigateUpdatesRequested?.Invoke();
        btnRunVpnDiag.Click += (_, _) => RunVpnDiagnosticsRequested?.Invoke();
        btnCopyProxyCmd.Click += (_, _) => _ = StatusBarViewModel.Instance.CopyProxyCmdToClipboardCmd.Execute().Subscribe(_ => { });
        btnOpenArchive.Click += (_, _) =>
        {
            var path = Utils.GetConfigPath();
            if (Directory.Exists(path))
            {
                ProcUtils.ProcessStart(path);
            }
        };
        btnPreviewMihomo.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await V2FluxConfigDialogs.ShowLoadedMihomoAsync(owner);
        };
        btnPreviewXray.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await V2FluxConfigDialogs.ShowLoadedXrayAsync(owner);
        };
        btnDisarmKs.Click += async (_, _) =>
        {
            await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
            StatusBarViewModel.Instance.RefreshHealth();
        };
        btnSaveSettings.Click += async (_, _) => await SaveSettingsAsync();

        togKillSwitchSettings.IsCheckedChanged += (_, _) =>
        {
            if (_syncingKs) return;
            var target = togKillSwitchSettings.IsChecked == true;
            if (target == StatusBarViewModel.Instance.KillSwitchOn) return;
            _ = StatusBarViewModel.Instance.ToggleKillSwitchCmd.Execute().Subscribe(_ => { });
        };

        LoadFromConfig();

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null) return;

            this.BindCommand(ViewModel, vm => vm.SubSettingCmd, v => v.btnOpenSubs).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateCmd, v => v.btnSubUpdAllDirect).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubUpdateViaProxyCmd, v => v.btnSubUpdAllProxy).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OptionSettingCmd, v => v.btnOptionSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OptionSettingCmd, v => v.btnOptionCores).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.DNSSettingCmd, v => v.btnDnsSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RoutingSettingCmd, v => v.btnRoutingSetting).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetDefaultCmd, v => v.btnPresetDefault).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetRussiaCmd, v => v.btnPresetRussia).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RegionalPresetIranCmd, v => v.btnPresetIran).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.GlobalHotkeySettingCmd, v => v.btnGlobalHotkeys).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.OpenTheFileLocationCmd, v => v.btnOpenLocation).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearServerStatisticsCmd, v => v.btnClearStats).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RebootAsAdminCmd, v => v.btnRebootAdmin).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ReloadCmd, v => v.btnReloadService).DisposeWith(disposables);

            NotifyCollectionChangedEventHandler subChanged = (_, _) => RefreshSubRows();
            ViewModel.ProfilesViewModel.SubItems.CollectionChanged += subChanged;
            new ActionDisposable(() =>
            {
                if (ViewModel is not null)
                    ViewModel.ProfilesViewModel.SubItems.CollectionChanged -= subChanged;
            }).DisposeWith(disposables);
            RefreshSubRows();

            StatusBarViewModel.Instance.WhenAnyValue(x => x.KillSwitchOn)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(on =>
                {
                    _syncingKs = true;
                    try { togKillSwitchSettings.IsChecked = on; }
                    finally { _syncingKs = false; }
                    txtKsSummary.Text = on
                        ? "Включён. При сбое ядер или TUN прямой выход трафика блокируется."
                        : "Выключен. Сейчас при сбое в работе VPN трафик пойдёт через обычную сеть.";
                })
                .DisposeWith(disposables);

            LoadFromConfig();
        });
    }

    public void SelectCategory(int index)
    {
        Button[] buttons = [btnTabSubs, btnTabV2Flux, btnTabApp, btnTabSystem, btnTabTun, btnTabCore, btnTabDns, btnTabSpeed, btnTabCores];
        Control[] pages = [pageSubs, pageV2Flux, pageApp, pageSystem, pageTun, pageCore, pageDns, pageSpeed, pageCores];

        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Classes.Set("active", i == index);
            pages[i].IsVisible = i == index;
        }
    }

    private void SetDefaultSubMode(string mode)
    {
        _selectedDefaultSubMode = mode;
        btnModeV2Flux.Classes.Set("active", mode == "v2flux");
        btnModeV2RayN.Classes.Set("active", mode == "v2rayn");
        btnModeAsk.Classes.Set("active", mode == "ask");
    }

    private void RefreshSubRows()
    {
        _subRows.Clear();
        if (ViewModel is null)
        {
            txtNoSubs.IsVisible = true;
            return;
        }

        foreach (var sub in ViewModel.ProfilesViewModel.SubItems)
        {
            if (string.IsNullOrEmpty(sub.Id)) continue;
            _subRows.Add(new SettingsSubRow(sub));
        }
        txtNoSubs.IsVisible = _subRows.Count == 0;
    }

    private async void EditSubRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SubItem sub })
        {
            await AddOrEditSubAsync(sub);
        }
    }

    private async Task AddOrEditSubAsync(SubItem? existing)
    {
        if (ViewModel is null) return;

        var item = existing ?? new SubItem
        {
            SubItemType = ESubItemType.Subscription,
            Enabled = true,
            IsV2FluxManaged = _selectedDefaultSubMode == "v2flux",
            CustomCoreType = _selectedDefaultSubMode == "v2flux" ? ECoreType.Xray : null,
            UserAgent = _selectedDefaultSubMode == "v2flux"
                ? V2FluxConstants.UserAgentV2Flux
                : V2FluxConstants.UserAgentV2RayN,
        };

        var vm = new SubEditViewModel(item);
        if (await AppManager.Instance.WindowDialog.ShowDialogAsync(vm) == true)
        {
            await ViewModel.ProfilesViewModel.RefreshSubscriptions();
            RefreshSubRows();
        }
    }

    private void LoadFromConfig()
    {
        cmbLanguage.SelectedItem = Global.LanguageOptions.FirstOrDefault(x => x.Value == _config.UiItem.CurrentLanguage)
            ?? Global.LanguageOptions.FirstOrDefault();
        cmbFontSize.SelectedItem = FontSizes.FirstOrDefault(x => x.Value == _config.UiItem.CurrentFontSize)
            ?? FontSizes[0];

        var mode = string.IsNullOrWhiteSpace(_config.V2FluxItem.DefaultSubscriptionMode)
            ? "v2flux"
            : _config.V2FluxItem.DefaultSubscriptionMode.ToLowerInvariant();
        if (mode is not ("v2flux" or "v2rayn" or "ask")) mode = "v2flux";
        SetDefaultSubMode(mode);

        var stack = string.IsNullOrWhiteSpace(_config.TunModeItem.Stack)
            ? "system"
            : _config.TunModeItem.Stack.ToLowerInvariant();
        cmbTunStack.SelectedItem = TunStacks.Contains(stack) ? stack : "system";

        togDoubleClick.IsChecked = _config.UiItem.DoubleClick2Activate;
        togAutoRun.IsChecked = _config.GuiItem.AutoRun;
        togHide2Tray.IsChecked = _config.UiItem.Hide2TrayWhenClose;
        togShowTrafficCard.IsChecked = !_config.V2FluxItem.HideHomeTraffic;
        togEnableStatistics.IsChecked = _config.GuiItem.EnableStatistics;
        togDisplayRealTimeSpeed.IsChecked = _config.GuiItem.DisplayRealTimeSpeed;
        togAutoHideStartup.IsChecked = _config.UiItem.AutoHideStartup;
        togKeepOlderDedupl.IsChecked = _config.GuiItem.KeepOlderDedupl;
        togEnableDragDropSort.IsChecked = _config.UiItem.EnableDragDropSort;
        txtGeoAutoUpdateInterval.Text = _config.RoutingBasicItem.AutoUpdateInterval.ToString();
        txtSubConvertUrl.Text = _config.GuiItem.SubConvertUrl ?? string.Empty;

        togDirectDns.IsChecked = _config.V2FluxItem.DirectDnsForDirectRules;
        togDirectXrayEgress.IsChecked = _config.V2FluxItem.DirectXrayEgress;
        togXrayRouteOnly.IsChecked = _config.TunModeItem.XrayRouteOnly;
        togAutoRoute.IsChecked = _config.TunModeItem.AutoRoute;
        togStrictRoute.IsChecked = _config.TunModeItem.StrictRoute;
        togEnableIpv6.IsChecked = _config.TunModeItem.EnableIPv6Address;
        togEnableLegacyProtect.IsChecked = _config.TunModeItem.EnableLegacyProtect;
        cmbTunMtu.SelectedItem = TunMtus.Contains(_config.TunModeItem.Mtu) ? _config.TunModeItem.Mtu : 1500;
        var icmp = _config.TunModeItem.IcmpRouting ?? "reply";
        cmbTunIcmp.SelectedItem = TunIcmpModes.Contains(icmp) ? icmp : "reply";
        txtTunIpv4.Text = _config.TunModeItem.IPv4Address ?? string.Empty;
        txtTunIpv6.Text = _config.TunModeItem.IPv6Address ?? string.Empty;
        togConfirmTunDisable.IsChecked = _config.V2FluxItem.ConfirmTunDisable;

        txtSpeedTimeout.Text = _config.SpeedTestItem.SpeedTestTimeout.ToString();
        txtSpeedPingUrl.Text = _config.SpeedTestItem.SpeedPingTestUrl ?? string.Empty;
        txtSpeedTestUrl.Text = _config.SpeedTestItem.SpeedTestUrl ?? string.Empty;
        txtMixedConcurrency.Text = _config.SpeedTestItem.MixedConcurrencyCount.ToString();
        txtUdpTestTarget.Text = _config.SpeedTestItem.UdpTestTarget ?? string.Empty;
        txtIpApiUrl.Text = _config.SpeedTestItem.IPAPIUrl ?? string.Empty;

        // pageCore
        var inbound = _config.Inbound?.FirstOrDefault();
        if (inbound is not null)
        {
            txtLocalPort.Text = inbound.LocalPort.ToString();
            togSecondLocalPort.IsChecked = inbound.SecondLocalPortEnabled;
            togUdpEnabled.IsChecked = inbound.UdpEnabled;
            togSniffingEnabled.IsChecked = inbound.SniffingEnabled;
            togAllowLan.IsChecked = inbound.AllowLANConn;
        }
        var logLvl = _config.CoreBasicItem?.Loglevel ?? "warning";
        cmbLogLevel.SelectedItem = LogLevels.Contains(logLvl) ? logLvl : "warning";
        togCoreLogEnabled.IsChecked = _config.CoreBasicItem?.LogEnabled == true;
        togGuiLogEnabled.IsChecked = _config.GuiItem.EnableLog;
        cmbDefFingerprint.SelectedItem = _config.CoreBasicItem?.DefFingerprint;
        cmbDefUserAgent.SelectedItem = _config.CoreBasicItem?.DefUserAgent;
        togEnableFragment.IsChecked = _config.CoreBasicItem?.EnableFragment == true;
        togEnableFinalFragment.IsChecked = _config.CoreBasicItem?.EnableFinalFragment == true;
        togSboxCacheFile.IsChecked = _config.CoreBasicItem?.EnableCacheFile4Sbox == true;
        txtMuxConcurrency.Text = _config.Mux4RayItem?.Concurrency?.ToString() ?? string.Empty;
        txtMuxXudpConcurrency.Text = _config.Mux4RayItem?.XudpConcurrency?.ToString() ?? string.Empty;
        txtSendThrough.Text = _config.CoreBasicItem?.SendThrough ?? string.Empty;

        // pageCores
        _config.CoreTypeItem ??= [];
        _coreTypeRows.Clear();
        foreach (var cfgType in ConfigurableConfigTypes)
        {
            var entry = _config.CoreTypeItem.FirstOrDefault(x => x.ConfigType == cfgType);
            var cur = entry?.CoreType.ToString() ?? nameof(ECoreType.Xray);
            if (!CoreOptions.Contains(cur)) cur = nameof(ECoreType.Xray);
            _coreTypeRows.Add(new CoreTypeRow(cfgType, cur, CoreOptions));
        }
    }

    private async Task SaveSettingsAsync()
    {
        btnSaveSettings.IsEnabled = false;
        txtStatus.Text = string.Empty;
        try
        {
            var oldLang = _config.UiItem.CurrentLanguage;
            var oldAutoRun = _config.GuiItem.AutoRun;
            var oldHideTraffic = _config.V2FluxItem.HideHomeTraffic;
            var oldStats = _config.GuiItem.EnableStatistics;
            var oldRtSpeed = _config.GuiItem.DisplayRealTimeSpeed;
            var oldStack = _config.TunModeItem.Stack;
            var oldMtu = _config.TunModeItem.Mtu;
            var oldIcmp = _config.TunModeItem.IcmpRouting;
            var oldLegacyProtect = _config.TunModeItem.EnableLegacyProtect;
            var oldIpv4Addr = _config.TunModeItem.IPv4Address;
            var oldIpv6Addr = _config.TunModeItem.IPv6Address;
            var oldDirectDns = _config.V2FluxItem.DirectDnsForDirectRules;
            var oldDirectEgress = _config.V2FluxItem.DirectXrayEgress;
            var oldRouteOnly = _config.TunModeItem.XrayRouteOnly;
            var oldAutoRoute = _config.TunModeItem.AutoRoute;
            var oldStrictRoute = _config.TunModeItem.StrictRoute;
            var oldIpv6 = _config.TunModeItem.EnableIPv6Address;

            if (cmbLanguage.SelectedItem is LanguageOption langOpt) _config.UiItem.CurrentLanguage = langOpt.Value;
            if (cmbFontSize.SelectedItem is IntChoiceItem fontOpt) _config.UiItem.CurrentFontSize = fontOpt.Value;
            _config.V2FluxItem.DefaultSubscriptionMode = _selectedDefaultSubMode;
            if (cmbTunStack.SelectedItem is string stackOpt) _config.TunModeItem.Stack = stackOpt;
            if (cmbTunMtu.SelectedItem is int mtuOpt) _config.TunModeItem.Mtu = mtuOpt;
            if (cmbTunIcmp.SelectedItem is string icmpOpt) _config.TunModeItem.IcmpRouting = icmpOpt;

            _config.UiItem.DoubleClick2Activate = togDoubleClick.IsChecked == true;
            _config.GuiItem.AutoRun = togAutoRun.IsChecked == true;
            _config.UiItem.Hide2TrayWhenClose = togHide2Tray.IsChecked == true;
            _config.V2FluxItem.HideHomeTraffic = togShowTrafficCard.IsChecked != true;
            _config.GuiItem.EnableStatistics = togEnableStatistics.IsChecked == true;
            _config.GuiItem.DisplayRealTimeSpeed = togDisplayRealTimeSpeed.IsChecked == true;
            _config.UiItem.AutoHideStartup = togAutoHideStartup.IsChecked == true;
            _config.GuiItem.KeepOlderDedupl = togKeepOlderDedupl.IsChecked == true;
            _config.UiItem.EnableDragDropSort = togEnableDragDropSort.IsChecked == true;
            if (int.TryParse(txtGeoAutoUpdateInterval.Text?.Trim(), out var geoInterval) && geoInterval >= 0)
            {
                _config.RoutingBasicItem.AutoUpdateInterval = geoInterval;
            }
            _config.GuiItem.SubConvertUrl = txtSubConvertUrl.Text?.Trim() ?? string.Empty;

            _config.V2FluxItem.DirectDnsForDirectRules = togDirectDns.IsChecked == true;
            _config.V2FluxItem.DirectXrayEgress = togDirectXrayEgress.IsChecked == true;
            _config.TunModeItem.XrayRouteOnly = togXrayRouteOnly.IsChecked == true;
            _config.TunModeItem.AutoRoute = togAutoRoute.IsChecked == true;
            _config.TunModeItem.StrictRoute = togStrictRoute.IsChecked == true;
            _config.TunModeItem.EnableIPv6Address = togEnableIpv6.IsChecked == true;
            _config.TunModeItem.EnableLegacyProtect = togEnableLegacyProtect.IsChecked == true;
            if (!string.IsNullOrWhiteSpace(txtTunIpv4.Text)) _config.TunModeItem.IPv4Address = txtTunIpv4.Text.Trim();
            if (!string.IsNullOrWhiteSpace(txtTunIpv6.Text)) _config.TunModeItem.IPv6Address = txtTunIpv6.Text.Trim();
            _config.V2FluxItem.ConfirmTunDisable = togConfirmTunDisable.IsChecked == true;

            if (int.TryParse(txtSpeedTimeout.Text?.Trim(), out var timeout) && timeout > 0)
            {
                _config.SpeedTestItem.SpeedTestTimeout = timeout;
            }
            if (!string.IsNullOrWhiteSpace(txtSpeedPingUrl.Text))
            {
                _config.SpeedTestItem.SpeedPingTestUrl = txtSpeedPingUrl.Text.Trim();
            }
            if (!string.IsNullOrWhiteSpace(txtSpeedTestUrl.Text))
            {
                _config.SpeedTestItem.SpeedTestUrl = txtSpeedTestUrl.Text.Trim();
            }
            if (int.TryParse(txtMixedConcurrency.Text?.Trim(), out var mixedCount) && mixedCount > 0)
            {
                _config.SpeedTestItem.MixedConcurrencyCount = mixedCount;
            }
            if (!string.IsNullOrWhiteSpace(txtUdpTestTarget.Text))
            {
                _config.SpeedTestItem.UdpTestTarget = txtUdpTestTarget.Text.Trim();
            }
            _config.SpeedTestItem.IPAPIUrl = txtIpApiUrl.Text?.Trim() ?? string.Empty;

            // pageCore
            var coreChanged = false;
            var inbound = _config.Inbound?.FirstOrDefault();
            if (inbound is not null)
            {
                if (int.TryParse(txtLocalPort.Text?.Trim(), out var lp) && lp is > 0 and < 65536 && inbound.LocalPort != lp)
                {
                    inbound.LocalPort = lp;
                    coreChanged = true;
                }
                coreChanged |= inbound.SecondLocalPortEnabled != (togSecondLocalPort.IsChecked == true);
                inbound.SecondLocalPortEnabled = togSecondLocalPort.IsChecked == true;
                coreChanged |= inbound.UdpEnabled != (togUdpEnabled.IsChecked == true);
                inbound.UdpEnabled = togUdpEnabled.IsChecked == true;
                coreChanged |= inbound.SniffingEnabled != (togSniffingEnabled.IsChecked == true);
                inbound.SniffingEnabled = togSniffingEnabled.IsChecked == true;
                coreChanged |= inbound.AllowLANConn != (togAllowLan.IsChecked == true);
                inbound.AllowLANConn = togAllowLan.IsChecked == true;
            }
            _config.CoreBasicItem ??= new();
            if (cmbLogLevel.SelectedItem is string ll && _config.CoreBasicItem.Loglevel != ll)
            {
                _config.CoreBasicItem.Loglevel = ll;
                coreChanged = true;
            }
            coreChanged |= _config.CoreBasicItem.LogEnabled != (togCoreLogEnabled.IsChecked == true);
            _config.CoreBasicItem.LogEnabled = togCoreLogEnabled.IsChecked == true;
            _config.GuiItem.EnableLog = togGuiLogEnabled.IsChecked == true;
            if (cmbDefFingerprint.SelectedItem is string fp) _config.CoreBasicItem.DefFingerprint = fp;
            if (cmbDefUserAgent.SelectedItem is string ua) _config.CoreBasicItem.DefUserAgent = ua;
            coreChanged |= _config.CoreBasicItem.EnableFragment != (togEnableFragment.IsChecked == true);
            _config.CoreBasicItem.EnableFragment = togEnableFragment.IsChecked == true;
            coreChanged |= _config.CoreBasicItem.EnableFinalFragment != (togEnableFinalFragment.IsChecked == true);
            _config.CoreBasicItem.EnableFinalFragment = togEnableFinalFragment.IsChecked == true;
            coreChanged |= _config.CoreBasicItem.EnableCacheFile4Sbox != (togSboxCacheFile.IsChecked == true);
            _config.CoreBasicItem.EnableCacheFile4Sbox = togSboxCacheFile.IsChecked == true;
            _config.CoreBasicItem.SendThrough = txtSendThrough.Text?.Trim() ?? string.Empty;
            _config.Mux4RayItem ??= new();
            if (int.TryParse(txtMuxConcurrency.Text?.Trim(), out var muxC) && muxC >= 0) _config.Mux4RayItem.Concurrency = muxC;
            if (int.TryParse(txtMuxXudpConcurrency.Text?.Trim(), out var xudpC) && xudpC >= 0) _config.Mux4RayItem.XudpConcurrency = xudpC;

            // pageCores
            _config.CoreTypeItem ??= [];
            foreach (var row in _coreTypeRows)
            {
                if (!Enum.TryParse<ECoreType>(row.SelectedCore, out var parsedCore)) continue;
                var existing = _config.CoreTypeItem.FirstOrDefault(x => x.ConfigType == row.ConfigType);
                if (existing is null)
                {
                    _config.CoreTypeItem.Add(new CoreTypeItem { ConfigType = row.ConfigType, CoreType = parsedCore });
                    coreChanged = true;
                }
                else if (existing.CoreType != parsedCore)
                {
                    existing.CoreType = parsedCore;
                    coreChanged = true;
                }
            }

            if (await ConfigTextHandler.SaveConfig() != 0)
            {
                txtStatus.Text = "Ошибка сохранения.";
                return;
            }

            if (oldAutoRun != _config.GuiItem.AutoRun)
            {
                await AutoStartupHandler.UpdateTask(_config);
            }

            if (oldHideTraffic != _config.V2FluxItem.HideHomeTraffic)
            {
                TrafficVisibilityChanged?.Invoke();
            }

            if (!string.Equals(oldLang, _config.UiItem.CurrentLanguage, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(_config.UiItem.CurrentLanguage))
            {
                Thread.CurrentThread.CurrentUICulture = new CultureInfo(_config.UiItem.CurrentLanguage);
                (Application.Current as App)?.RefreshTrayMenu();
            }

            var reloadNeeded = coreChanged
                || oldStats != _config.GuiItem.EnableStatistics
                || oldRtSpeed != _config.GuiItem.DisplayRealTimeSpeed
                || !string.Equals(oldStack, _config.TunModeItem.Stack, StringComparison.OrdinalIgnoreCase)
                || oldMtu != _config.TunModeItem.Mtu
                || !string.Equals(oldIcmp, _config.TunModeItem.IcmpRouting, StringComparison.OrdinalIgnoreCase)
                || oldLegacyProtect != _config.TunModeItem.EnableLegacyProtect
                || !string.Equals(oldIpv4Addr, _config.TunModeItem.IPv4Address, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(oldIpv6Addr, _config.TunModeItem.IPv6Address, StringComparison.OrdinalIgnoreCase)
                || oldDirectDns != _config.V2FluxItem.DirectDnsForDirectRules
                || oldDirectEgress != _config.V2FluxItem.DirectXrayEgress
                || oldRouteOnly != _config.TunModeItem.XrayRouteOnly
                || oldAutoRoute != _config.TunModeItem.AutoRoute
                || oldStrictRoute != _config.TunModeItem.StrictRoute
                || oldIpv6 != _config.TunModeItem.EnableIPv6Address;

            if (reloadNeeded)
            {
                txtStatus.Text = "Сохранено · перезапуск ядер…";
                NoticeManager.Instance.SendMessageEx("Настройки сохранены. Перезапускаем ядра…");
                StatusBarViewModel.Instance.ReloadRequested.Publish();
            }
            else
            {
                txtStatus.Text = "Сохранено";
                NoticeManager.Instance.SendMessageEx("Настройки сохранены.");
            }
        }
        catch (Exception ex)
        {
            txtStatus.Text = $"Ошибка: {ex.GetType().Name}";
        }
        finally
        {
            btnSaveSettings.IsEnabled = true;
        }
    }
}
