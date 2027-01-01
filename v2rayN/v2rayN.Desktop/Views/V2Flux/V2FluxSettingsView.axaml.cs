#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Views.V2Flux;

public sealed class SettingsSubRow
{
    public SubItem Sub { get; }
    public string Title => string.IsNullOrWhiteSpace(Sub.Remarks) ? Loc.Get("V2F_Untitled") : Sub.Remarks;
    public string ModeLabel => ManagedProfilePolicy.IsManagedSubscription(Sub)
        ? "v2Flux"
        : string.IsNullOrWhiteSpace(Sub.UserAgent) || Sub.UserAgent.StartsWith("v2rayN", StringComparison.OrdinalIgnoreCase)
            ? "v2RayN"
            : Loc.Get("V2F_Custom");
    public bool HasUrl => !string.IsNullOrWhiteSpace(Sub.Url);
    public string UrlText => HasUrl ? Sub.Url! : "—";
    public string MaskedUrlText => HasUrl ? Loc.Get("V2F_SubUrlHoverHint") : "—";
    public string MetaSubtitle
    {
        get
        {
            var ua = string.IsNullOrWhiteSpace(Sub.UserAgent) ? Loc.Get("V2F_S344") : Sub.UserAgent;
            var minutes = Sub.AutoUpdateInterval;
            var intervalText = minutes > 0
                ? (minutes >= 60 ? Loc.Format("V2F_AutoHours", Math.Max(1, minutes / 60)) : Loc.Format("V2F_AutoMinutes", minutes))
                : string.Empty;
            var trimmedInterval = intervalText.TrimStart(' ', '·', '•');
            return string.IsNullOrEmpty(trimmedInterval)
                ? $"UA: {ua}"
                : $"{trimmedInterval} · UA: {ua}";
        }
    }
    public string Subtitle
    {
        get
        {
            var url = string.IsNullOrWhiteSpace(Sub.Url) ? "—" : Sub.Url;
            var ua = string.IsNullOrWhiteSpace(Sub.UserAgent) ? Loc.Get("V2F_S344") : Sub.UserAgent;
            var minutes = Sub.AutoUpdateInterval;
            var intervalText = minutes > 0
                ? (minutes >= 60 ? Loc.Format("V2F_AutoHours", Math.Max(1, minutes / 60)) : Loc.Format("V2F_AutoMinutes", minutes))
                : string.Empty;
            return $"{url}{intervalText} · UA: {ua}";
        }
    }

    public SettingsSubRow(SubItem sub) => Sub = sub;
}

public sealed class CoreTypeRow
{
    private string _selectedCore;
    private readonly Action<string>? _onChanged;

    public EConfigType ConfigType { get; }
    public string Label => ConfigType.ToString();
    public string[] Options { get; }
    public string SelectedCore
    {
        get => _selectedCore;
        set
        {
            if (_selectedCore == value)
            {
                return;
            }
            _selectedCore = value;
            _onChanged?.Invoke(value);
        }
    }

    public CoreTypeRow(EConfigType configType, string selectedCore, string[] options, Action<string>? onChanged = null)
    {
        ConfigType = configType;
        _selectedCore = selectedCore;
        Options = options;
        _onChanged = onChanged;
    }
}

public partial class V2FluxSettingsView : ReactiveUserControl<MainWindowViewModel>
{
    private sealed record IntChoiceItem(int Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly string[] TunStacks = ["system", "gvisor", "mixed"];
    private static readonly int[] TunMtus = [1280, 1408, 1420, 1500, 4064, 9000, 65535];
    private static readonly string[] TunIcmpModes = ["rule", "direct", "unreachable", "drop", "reply", ""];
    private static readonly string[] LogLevels = ["debug", "info", "warning", "error", "none"];
    private static readonly string[] CoreOptions = [nameof(ECoreType.Xray), nameof(ECoreType.sing_box), nameof(ECoreType.mihomo)];
    private static readonly EConfigType[] ConfigurableConfigTypes =
    [
        EConfigType.VMess, EConfigType.Custom, EConfigType.Shadowsocks,
        EConfigType.SOCKS, EConfigType.VLESS, EConfigType.Trojan,
        EConfigType.Hysteria2, EConfigType.WireGuard, EConfigType.MASQUE
    ];

    private sealed record FontChoiceItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record StringChoiceItem(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static StringChoiceItem[] CreateSubTrafficDisplayModes() =>
    [
        new("sub_card", Loc.Get("V2F_SubTrafficInSubCard")),
        new("under_button", Loc.Get("V2F_SubTrafficUnderButton")),
        new("both", Loc.Get("V2F_SubTrafficBoth")),
        new("hide_if_unlimited", Loc.Get("V2F_SubTrafficHideUnlimited")),
    ];

    private static IntChoiceItem[] CreateFontSizes()
    {
        var list = new List<IntChoiceItem> { new(0, Loc.Get("V2F_S277")) };
        for (var size = 10; size <= 24; size++)
        {
            list.Add(new(size, $"{size} px"));
        }
        return list.ToArray();
    }

    private static readonly Lazy<string[]> SystemFontNames = new(() =>
        Avalonia.Media.FontManager.Current.SystemFonts.Select(f => f.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray());

    private static FontChoiceItem[] CreateFontFamilies(IReadOnlyList<string>? names = null)
    {
        var list = new List<FontChoiceItem> { new(string.Empty, Loc.Get("V2F_FontAuto")) };
        if (names is not null)
        {
            foreach (var name in names)
            {
                list.Add(new(name, name));
            }
        }
        return list.ToArray();
    }

    private IntChoiceItem[] _fontSizes = CreateFontSizes();
    private FontChoiceItem[] _fontFamilies = CreateFontFamilies();
    private bool _systemFontsLoading;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private StringChoiceItem[] _subTrafficDisplayModes = CreateSubTrafficDisplayModes();
    private readonly Config _config;
    private readonly V2FluxSettingsState _settings;
    private bool _savingCore;
    private readonly List<Action> _loaders = [];
    private readonly List<Action> _coreLoaders = [];
    private readonly ObservableCollection<SettingsSubRow> _subRows = [];
    private readonly ObservableCollection<CoreTypeRow> _coreTypeRows = [];
    private string _selectedDefaultSubMode = "v2flux";
    private bool _loadingConfig;

    public bool HasPendingCoreChanges { get; private set; }

    public event Action? OpenBackupAndRestoreRequested;
    public event Action? OpenSubscriptionWorkflowRequested;
    public event Action? OpenUwpLoopbackRequested;
    public event Action? OpenFullConfigTemplateRequested;
    public event Action? NavigateUpdatesRequested;
    public event Action? TrafficVisibilityChanged;
    public event Action? SubscriptionTrafficDisplayChanged;
    public event Action<int>? FontSizeChanged;
    public event Action<string>? FontFamilyChanged;

    public V2FluxSettingsView() : this(new SettingsSaveService(
        ConfigTextHandler.SaveSettingsAsync, () => StatusBarViewModel.Instance.ReloadRequested.Publish()))
    {
    }

    internal V2FluxSettingsView(SettingsSaveService settings)
    {
        _settings = new(settings);
        InitializeComponent();

        _config = ConfigTextHandler.Config;
        _config.V2FluxItem ??= new();
        _config.TunModeItem ??= new();
        _config.SpeedTestItem ??= new();
        _config.CoreBasicItem ??= new();
        _config.Mux4RayItem ??= new();

        lstSettingsSubs.ItemsSource = _subRows;
        lstCoreTypes.ItemsSource = _coreTypeRows;

        cmbLanguage.ItemsSource = Global.LanguageOptions;
        cmbFontSize.ItemsSource = _fontSizes;
        cmbFontFamily.ItemsSource = _fontFamilies;
        BeginLoadSystemFonts();
        cmbSubTrafficDisplay.ItemsSource = _subTrafficDisplayModes;
        cmbTunStack.ItemsSource = TunStacks;
        cmbTunMtu.ItemsSource = TunMtus;
        cmbTunIcmp.ItemsSource = TunIcmpModes;
        cmbLogLevel.ItemsSource = LogLevels;
        cmbDefFingerprint.ItemsSource = Global.Fingerprints;
        cmbDefUserAgent.ItemsSource = Global.UserAgent;
        cmbRootCertProvider.ItemsSource = Global.RootCertProviders;

        if (!Utils.IsWindows())
        {
            rowHotkeys.IsVisible = false;
            rowRebootAdmin.IsVisible = false;
            rowUwpLoopback.IsVisible = false;
        }
        else if (!File.Exists(Utils.GetBaseDirectory(Path.Combine("bin", "EnableLoopback.exe")))
            && !File.Exists(Utils.GetBinPath("EnableLoopback.exe")))
        {
            rowUwpLoopback.IsVisible = false;
        }

        btnTabSubs.Click += (_, _) => SelectCategory(0);
        btnTabV2Flux.Click += (_, _) => SelectCategory(1);
        btnTabApp.Click += (_, _) => SelectCategory(2);
        btnTabUi.Click += (_, _) => SelectCategory(3);
        btnTabSystem.Click += (_, _) => SelectCategory(4);
        btnTabTun.Click += (_, _) => SelectCategory(5);
        btnTabCore.Click += (_, _) => SelectCategory(6);
        btnTabDns.Click += (_, _) => SelectCategory(7);
        btnTabSpeed.Click += (_, _) => SelectCategory(8);
        btnTabCores.Click += (_, _) => SelectCategory(9);
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplySettingsSearch();
        };
        txtSettingsSearch.TextChanged += (_, _) =>
        {
            _searchTimer.Stop();
            _searchTimer.Start();
        };

        btnModeV2Flux.Click += (_, _) => V2FluxUiAction.Dispatch(() => SetDefaultSubModeAsync("v2flux"));
        btnModeV2RayN.Click += (_, _) => V2FluxUiAction.Dispatch(() => SetDefaultSubModeAsync("v2rayn"));
        btnModeAsk.Click += (_, _) => V2FluxUiAction.Dispatch(() => SetDefaultSubModeAsync("ask"));
        btnTunStackHelp.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
            {
                await new V2FluxDocWindow(Loc.Get("V2F_TunStackHelpTitle"), Loc.Get("V2F_TunStackHelpBody")).ShowDialog(owner);
            }
        });

        btnAddSubInline.Click += (_, _) => V2FluxUiAction.Dispatch(() => AddOrEditSubAsync(null));
        btnBackupAndRestore.Click += (_, _) => OpenBackupAndRestoreRequested?.Invoke();
        btnSubWorkflow.Click += (_, _) => OpenSubscriptionWorkflowRequested?.Invoke();
        btnUwpLoopback.Click += (_, _) => OpenUwpLoopbackRequested?.Invoke();
        btnFullTemplate.Click += (_, _) => OpenFullConfigTemplateRequested?.Invoke();
        btnSysUpdates.Click += (_, _) => NavigateUpdatesRequested?.Invoke();
        btnCopyProxyCmd.Click += (_, _) => StatusBarViewModel.Instance.CopyProxyCmdToClipboardCmd.ExecuteSafe("Settings.CopyProxyCmd");
        btnOpenArchive.Click += (_, _) =>
        {
            var path = Utils.GetConfigPath();
            if (Directory.Exists(path))
            {
                ProcUtils.ProcessStart(path);
            }
        };
        btnPreviewMihomo.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await V2FluxConfigDialogs.ShowLoadedMihomoAsync(owner);
        });
        btnPreviewXray.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (TopLevel.GetTopLevel(this) is Window owner)
                await V2FluxConfigDialogs.ShowLoadedXrayAsync(owner);
        });
        btnDisarmKs.Click += (_, _) => V2FluxUiAction.Dispatch(() =>
            V2FluxKillSwitchUiActions.DisarmAsync([btnDisarmKs]));
        btnDiscardCoreChanges.Click += (_, _) =>
        {
            _settings.Discard();
            LoadFromConfig(coreOnly: true);
            SetCoreDirty(false);
            txtStatus.Text = Loc.Get("V2F_Discarded");
        };
        btnSaveSettings.Click += (_, _) => V2FluxUiAction.Dispatch(() => SaveCoreSettingsAsync());

        btnSettingsKsOff.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxKillSwitchUiActions.SetModeAsync(KillSwitchMode.Off, "Settings.SetKillSwitchMode", ApplySettingsKillSwitchModeVisual, () => ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode)));
        btnSettingsKsTunnel.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxKillSwitchUiActions.SetModeAsync(KillSwitchMode.TunnelOnly, "Settings.SetKillSwitchMode", ApplySettingsKillSwitchModeVisual, () => ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode)));
        btnSettingsKsStrict.Click += (_, _) => V2FluxUiAction.Dispatch(() => V2FluxKillSwitchUiActions.SetModeAsync(KillSwitchMode.Strict, "Settings.SetKillSwitchMode", ApplySettingsKillSwitchModeVisual, () => ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode)));
        ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode);

        Loc.Watch(this, RefreshLanguage);
        RegisterSettings();
        LoadFromConfig();
        SetCoreDirty(false);

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null)
            {
                return;
            }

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

            NotifyCollectionChangedEventHandler subChanged = (_, _) => Dispatcher.UIThread.Post(RefreshSubRows);
            var subscriptions = ViewModel.ProfilesViewModel.SubItems;
            subscriptions.CollectionChanged += subChanged;
            new ActionDisposable(() =>
            {
                subscriptions.CollectionChanged -= subChanged;
            }).DisposeWith(disposables);
            RefreshSubRows();

            Action onGuardChanged = () => Dispatcher.UIThread.Post(() =>
            {
                if (!V2FluxKillSwitchUiActions.IsSettingMode)
                {
                    ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode);
                }
            });
            V2FluxHost.GuardChanged += onGuardChanged;
            new ActionDisposable(() => V2FluxHost.GuardChanged -= onGuardChanged).DisposeWith(disposables);

            StatusBarViewModel.Instance.WhenAnyValue(x => x.KillSwitchOn)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    if (!V2FluxKillSwitchUiActions.IsSettingMode)
                    {
                        ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode);
                    }
                })
                .DisposeWith(disposables);

            StatusBarViewModel.Instance.WhenAnyValue(x => x.IsHealthBusy)
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(isBusy =>
                {
                    if (_settings.ObserveBusy(isBusy))
                    {
                        CompleteCoreReloadStatus();
                    }
                })
                .DisposeWith(disposables);

            if (!HasPendingCoreChanges)
            {
                LoadFromConfig();
            }
        });
    }

    #region Declarative Settings Registry (single source of truth)

    private void RefreshLanguage()
    {
        _loadingConfig = true;
        try
        {
            var size = (cmbFontSize.SelectedItem as IntChoiceItem)?.Value ?? _config.UiItem.CurrentFontSize;
            _fontSizes = CreateFontSizes();
            cmbFontSize.ItemsSource = _fontSizes;
            cmbFontSize.SelectedItem = _fontSizes.FirstOrDefault(x => x.Value == size) ?? _fontSizes[0];

            var family = (cmbFontFamily.SelectedItem as FontChoiceItem)?.Value ?? (_config.UiItem.CurrentFontFamily ?? string.Empty);
            var cachedNames = SystemFontNames.IsValueCreated ? SystemFontNames.Value : null;
            _fontFamilies = CreateFontFamilies(cachedNames);
            cmbFontFamily.ItemsSource = _fontFamilies;
            cmbFontFamily.SelectedItem = _fontFamilies.FirstOrDefault(x => string.Equals(x.Value, family, StringComparison.OrdinalIgnoreCase)) ?? _fontFamilies[0];

            var trafficMode = (cmbSubTrafficDisplay.SelectedItem as StringChoiceItem)?.Value ?? _config.V2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode();
            _subTrafficDisplayModes = CreateSubTrafficDisplayModes();
            cmbSubTrafficDisplay.ItemsSource = _subTrafficDisplayModes;
            cmbSubTrafficDisplay.SelectedItem = _subTrafficDisplayModes.FirstOrDefault(x => string.Equals(x.Value, trafficMode, StringComparison.OrdinalIgnoreCase)) ?? _subTrafficDisplayModes[0];
        }
        finally
        {
            _loadingConfig = false;
        }
        ApplySettingsKillSwitchModeVisual(V2FluxHost.Guard.KillSwitchMode);
        SetCoreDirty(HasPendingCoreChanges);
        RefreshSubRows();
    }

    private void RegisterSettings()
    {
        // Language & Font (immediate)
        _loaders.Add(() =>
            cmbLanguage.SelectedItem = Global.LanguageOptions.FirstOrDefault(x => x.Value == _config.UiItem.CurrentLanguage)
                ?? Global.LanguageOptions.FirstOrDefault());
        cmbLanguage.SelectionChanged += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (_loadingConfig || cmbLanguage.SelectedItem is not LanguageOption langOpt)
            {
                return;
            }
            if (!_settings.IsPending(cmbLanguage) &&
                string.Equals(_config.UiItem.CurrentLanguage, langOpt.Value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            await SaveImmediateAsync(cmbLanguage,
                config => config.UiItem.CurrentLanguage = langOpt.Value,
                () => cmbLanguage.SelectedItem = Global.LanguageOptions.FirstOrDefault(x => x.Value == _config.UiItem.CurrentLanguage),
                () =>
                {
                    if (!string.IsNullOrWhiteSpace(langOpt.Value))
                    {
                        Thread.CurrentThread.CurrentUICulture = new CultureInfo(langOpt.Value);
                        V2FluxLocalization.Apply(langOpt.Value);
                        (Application.Current as App)?.RefreshTrayMenu();
                    }
                    return Task.CompletedTask;
                });
        });

        _loaders.Add(() =>
            cmbFontSize.SelectedItem = _fontSizes.FirstOrDefault(x => x.Value == _config.UiItem.CurrentFontSize)
                ?? _fontSizes[0]);
        cmbFontSize.SelectionChanged += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (_loadingConfig || cmbFontSize.SelectedItem is not IntChoiceItem fontOpt)
            {
                return;
            }
            if (!_settings.IsPending(cmbFontSize) && _config.UiItem.CurrentFontSize == fontOpt.Value)
            {
                return;
            }
            await SaveImmediateAsync(cmbFontSize,
                config => config.UiItem.CurrentFontSize = fontOpt.Value,
                () => cmbFontSize.SelectedItem = _fontSizes.FirstOrDefault(x => x.Value == _config.UiItem.CurrentFontSize),
                () =>
                {
                    FontSizeChanged?.Invoke(fontOpt.Value);
                    return Task.CompletedTask;
                });
        });

        _loaders.Add(() =>
        {
            var current = _config.UiItem.CurrentFontFamily ?? string.Empty;
            cmbFontFamily.SelectedItem = _fontFamilies.FirstOrDefault(x => string.Equals(x.Value, current, StringComparison.OrdinalIgnoreCase))
                ?? _fontFamilies[0];
        });
        cmbFontFamily.SelectionChanged += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (_loadingConfig || cmbFontFamily.SelectedItem is not FontChoiceItem famOpt)
            {
                return;
            }
            var current = _config.UiItem.CurrentFontFamily ?? string.Empty;
            if (!_settings.IsPending(cmbFontFamily) && string.Equals(current, famOpt.Value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            await SaveImmediateAsync(cmbFontFamily,
                config => config.UiItem.CurrentFontFamily = famOpt.Value,
                () => cmbFontFamily.SelectedItem = _fontFamilies.FirstOrDefault(x => string.Equals(x.Value, _config.UiItem.CurrentFontFamily ?? string.Empty, StringComparison.OrdinalIgnoreCase)) ?? _fontFamilies[0],
                () =>
                {
                    FontFamilyChanged?.Invoke(famOpt.Value);
                    return Task.CompletedTask;
                });
        });

        // Default subscription mode (immediate)
        _loaders.Add(() =>
        {
            var mode = string.IsNullOrWhiteSpace(_config.V2FluxItem.DefaultSubscriptionMode)
                ? "v2flux"
                : _config.V2FluxItem.DefaultSubscriptionMode.ToLowerInvariant();
            SetDefaultSubMode(mode is ("v2flux" or "v2rayn" or "ask") ? mode : "v2flux");
        });

        // Immediate toggles
        BindImmediateToggle(togDoubleClick, () => _config.UiItem.DoubleClick2Activate, static (c, v) => c.UiItem.DoubleClick2Activate = v);
        BindImmediateToggle(togAutoRun, () => _config.GuiItem.AutoRun, static (c, v) => c.GuiItem.AutoRun = v, () => AutoStartupHandler.UpdateTask(_config));
        BindImmediateToggle(togHide2Tray, () => _config.UiItem.Hide2TrayWhenClose, static (c, v) => c.UiItem.Hide2TrayWhenClose = v);
        BindImmediateToggle(togShowTrafficCard, () => !_config.V2FluxItem.HideHomeTraffic, static (c, v) => c.V2FluxItem.HideHomeTraffic = !v, async () =>
        {
            TrafficVisibilityChanged?.Invoke();
            await StatisticsManager.Instance.Reconfigure(_config);
        });
        _loaders.Add(() =>
        {
            var mode = _config.V2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode();
            cmbSubTrafficDisplay.SelectedItem = _subTrafficDisplayModes.FirstOrDefault(x => string.Equals(x.Value, mode, StringComparison.OrdinalIgnoreCase))
                ?? _subTrafficDisplayModes[0];
        });
        cmbSubTrafficDisplay.SelectionChanged += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (_loadingConfig || cmbSubTrafficDisplay.SelectedItem is not StringChoiceItem modeOpt)
            {
                return;
            }
            var current = _config.V2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode();
            if (!_settings.IsPending(cmbSubTrafficDisplay) && string.Equals(current, modeOpt.Value, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            await SaveImmediateAsync(cmbSubTrafficDisplay,
                config => config.V2FluxItem.SubscriptionTrafficDisplayMode = modeOpt.Value,
                () =>
                {
                    var mode = _config.V2FluxItem.GetEffectiveSubscriptionTrafficDisplayMode();
                    cmbSubTrafficDisplay.SelectedItem = _subTrafficDisplayModes.FirstOrDefault(x => string.Equals(x.Value, mode, StringComparison.OrdinalIgnoreCase))
                        ?? _subTrafficDisplayModes[0];
                },
                () =>
                {
                    SubscriptionTrafficDisplayChanged?.Invoke();
                    return Task.CompletedTask;
                });
        });
        BindImmediateToggle(togAutoHideStartup, () => _config.UiItem.AutoHideStartup, static (c, v) => c.UiItem.AutoHideStartup = v);
        BindImmediateToggle(togKeepOlderDedupl, () => _config.GuiItem.KeepOlderDedupl, static (c, v) => c.GuiItem.KeepOlderDedupl = v);
        BindImmediateToggle(togEnableDragDropSort, () => _config.UiItem.EnableDragDropSort, static (c, v) => c.UiItem.EnableDragDropSort = v);
        BindImmediateToggle(togConfirmTunDisable, () => _config.V2FluxItem.ConfirmTunDisable, static (c, v) => c.V2FluxItem.ConfirmTunDisable = v);
        BindImmediateToggle(togKillSwitchAllowLan, () => _config.V2FluxItem.KillSwitchAllowLan, static (c, v) => c.V2FluxItem.KillSwitchAllowLan = v, async () =>
        {
            await V2FluxHost.Guard.RefreshIfArmedAsync();
        });
        BindImmediateToggle(togGuiLogEnabled, () => _config.GuiItem.EnableLog, static (c, v) => c.GuiItem.EnableLog = v, () =>
        {
            Logging.LoggingEnabled(_config.GuiItem.EnableLog);
            return Task.CompletedTask;
        });

        // Immediate text inputs (saved on LostFocus)
        BindImmediateNumber(txtGeoAutoUpdateInterval, () => _config.RoutingBasicItem.AutoUpdateInterval,
            static (c, v) => c.RoutingBasicItem.AutoUpdateInterval = v, minimum: 0);
        BindImmediateText(txtSubConvertUrl, () => _config.GuiItem.SubConvertUrl,
            static (c, v) => c.GuiItem.SubConvertUrl = v, allowEmpty: true);
        BindImmediateNumber(txtSpeedTimeout, () => _config.SpeedTestItem.SpeedTestTimeout,
            static (c, v) => c.SpeedTestItem.SpeedTestTimeout = v);
        BindImmediateText(txtSpeedPingUrl, () => _config.SpeedTestItem.SpeedPingTestUrl,
            static (c, v) => c.SpeedTestItem.SpeedPingTestUrl = v);
        BindImmediateText(txtSpeedTestUrl, () => _config.SpeedTestItem.SpeedTestUrl,
            static (c, v) => c.SpeedTestItem.SpeedTestUrl = v);
        BindImmediateNumber(txtMixedConcurrency, () => _config.SpeedTestItem.MixedConcurrencyCount,
            static (c, v) => c.SpeedTestItem.MixedConcurrencyCount = v);
        BindImmediateText(txtUdpTestTarget, () => _config.SpeedTestItem.UdpTestTarget,
            static (c, v) => c.SpeedTestItem.UdpTestTarget = v);
        BindImmediateText(txtIpApiUrl, () => _config.SpeedTestItem.IPAPIUrl,
            static (c, v) => c.SpeedTestItem.IPAPIUrl = v, allowEmpty: true);

        // Batched core-restart settings (applied together on SaveCoreSettingsAsync)
        BindCoreToggle(togGlobalIncludeReject, () => _config.V2FluxItem.GlobalIncludeSubscriptionReject, static (c, v) => c.V2FluxItem.GlobalIncludeSubscriptionReject = v);
        BindCoreToggle(togEnableStatistics, () => _config.GuiItem.EnableStatistics, static (c, v) => c.GuiItem.EnableStatistics = v);
        BindCoreToggle(togDisplayRealTimeSpeed, () => _config.GuiItem.DisplayRealTimeSpeed, static (c, v) => c.GuiItem.DisplayRealTimeSpeed = v);
        BindCoreToggle(togDirectDns, () => _config.V2FluxItem.DirectDnsForDirectRules, static (c, v) => c.V2FluxItem.DirectDnsForDirectRules = v);
        BindCoreToggle(togDirectXrayEgress, () => _config.V2FluxItem.DirectXrayEgress, static (c, v) => c.V2FluxItem.DirectXrayEgress = v);
        BindCoreToggle(togEndpointIndependentNat, () => _config.V2FluxItem.EndpointIndependentNat, static (c, v) => c.V2FluxItem.EndpointIndependentNat = v);
        BindCoreToggle(togXrayRouteOnly, () => _config.TunModeItem.XrayRouteOnly, static (c, v) => c.TunModeItem.XrayRouteOnly = v);
        BindCoreToggle(togAutoRoute, () => _config.TunModeItem.AutoRoute, static (c, v) => c.TunModeItem.AutoRoute = v);
        BindCoreToggle(togStrictRoute, () => _config.TunModeItem.StrictRoute, static (c, v) => c.TunModeItem.StrictRoute = v);
        BindCoreToggle(togEnableIpv6, () => _config.TunModeItem.EnableIPv6Address, static (c, v) => c.TunModeItem.EnableIPv6Address = v);
        BindCoreToggle(togEnableLegacyProtect, () => _config.TunModeItem.EnableLegacyProtect, static (c, v) => c.TunModeItem.EnableLegacyProtect = v);

        BindCoreCombo<string>(cmbTunStack,
            () => { var s = string.IsNullOrWhiteSpace(_config.TunModeItem.Stack) ? "system" : _config.TunModeItem.Stack.ToLowerInvariant(); return TunStacks.Contains(s) ? s : "system"; },
            static (c, v) => c.TunModeItem.Stack = v);
        BindCoreCombo<int>(cmbTunMtu,
            () => TunMtus.Contains(_config.TunModeItem.Mtu) ? _config.TunModeItem.Mtu : 1500,
            static (c, v) => c.TunModeItem.Mtu = v);
        BindCoreCombo<string>(cmbTunIcmp,
            () => { var s = _config.TunModeItem.IcmpRouting ?? "rule"; return TunIcmpModes.Contains(s) ? s : "rule"; },
            static (c, v) => c.TunModeItem.IcmpRouting = v);

        BindCoreText(txtTunIpv4, () => _config.TunModeItem.IPv4Address ?? string.Empty, static (c, v) =>
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                c.TunModeItem.IPv4Address = v;
            }
        });
        BindCoreText(txtTunIpv6, () => _config.TunModeItem.IPv6Address ?? string.Empty, static (c, v) =>
        {
            if (!string.IsNullOrWhiteSpace(v))
            {
                c.TunModeItem.IPv6Address = v;
            }
        });

        // pageCore (Inbound + CoreBasicItem + Mux4RayItem)
        BindCoreText(txtLocalPort, () => (_config.Inbound?.FirstOrDefault()?.LocalPort ?? 10808).ToString(), static (c, v) =>
        {
            var inbound = c.Inbound?.FirstOrDefault();
            if (inbound is not null && int.TryParse(v, out var lp) && lp is > 0 and < 65536)
            {
                inbound.LocalPort = lp;
            }
        });
        BindCoreToggle(togSecondLocalPort, () => _config.Inbound?.FirstOrDefault()?.SecondLocalPortEnabled == true, static (c, v) =>
        {
            if (c.Inbound?.FirstOrDefault() is { } i)
            {
                i.SecondLocalPortEnabled = v;
            }
        });
        BindCoreToggle(togUdpEnabled, () => _config.Inbound?.FirstOrDefault()?.UdpEnabled == true, static (c, v) =>
        {
            if (c.Inbound?.FirstOrDefault() is { } i)
            {
                i.UdpEnabled = v;
            }
        });
        BindCoreToggle(togSniffingEnabled, () => _config.Inbound?.FirstOrDefault()?.SniffingEnabled == true, static (c, v) =>
        {
            if (c.Inbound?.FirstOrDefault() is { } i)
            {
                i.SniffingEnabled = v;
            }
        });

        var destChecks = new (CheckBox Control, string Protocol)[]
        {
            (chkDestHttp, "http"),
            (chkDestTls, "tls"),
            (chkDestQuic, "quic"),
            (chkDestFakeDns, "fakedns"),
            (chkDestFakeDnsOthers, "fakedns+others")
        };
        _coreLoaders.Add(() =>
        {
            var current = _config.Inbound?.FirstOrDefault()?.DestOverride ?? [];
            foreach (var (control, protocol) in destChecks)
            {
                control.IsChecked = current.Contains(protocol, StringComparer.OrdinalIgnoreCase);
            }
        });
        void StageDestOverride()
        {
            var selected = destChecks
                .Where(x => x.Control.IsChecked == true)
                .Select(x => x.Protocol)
                .ToList();
            Stage(chkDestHttp, selected, static (c, list) =>
            {
                if (c.Inbound?.FirstOrDefault() is { } i)
                {
                    i.DestOverride = list.ToList();
                }
            });
        }
        foreach (var (control, _) in destChecks)
        {
            control.IsCheckedChanged += (_, _) => StageDestOverride();
        }
        BindCoreToggle(togAllowLan, () => _config.Inbound?.FirstOrDefault()?.AllowLANConn == true, static (c, v) =>
        {
            if (c.Inbound?.FirstOrDefault() is { } i)
            {
                i.AllowLANConn = v;
            }
        });

        BindCoreCombo<string>(cmbLogLevel,
            () => { var s = _config.CoreBasicItem?.Loglevel ?? "warning"; return LogLevels.Contains(s) ? s : "warning"; },
            static (c, v) => (c.CoreBasicItem ??= new()).Loglevel = v);
        BindCoreToggle(togCoreLogEnabled, () => _config.CoreBasicItem?.LogEnabled == true, static (c, v) => (c.CoreBasicItem ??= new()).LogEnabled = v);
        BindCoreCombo<string>(cmbDefFingerprint, () => _config.CoreBasicItem?.DefFingerprint ?? string.Empty, static (c, v) => (c.CoreBasicItem ??= new()).DefFingerprint = v);
        BindCoreCombo<string>(cmbDefUserAgent, () => _config.CoreBasicItem?.DefUserAgent, static (c, v) => (c.CoreBasicItem ??= new()).DefUserAgent = v);
        BindCoreCombo<string>(cmbRootCertProvider, () => _config.GuiItem?.RootCertProvider, static (c, v) => (c.GuiItem ??= new()).RootCertProvider = v);
        BindCoreToggle(togEnableFragment, () => _config.CoreBasicItem?.EnableFragment == true, static (c, v) => (c.CoreBasicItem ??= new()).EnableFragment = v);
        BindCoreToggle(togEnableFinalFragment, () => _config.CoreBasicItem?.EnableFinalFragment == true, static (c, v) => (c.CoreBasicItem ??= new()).EnableFinalFragment = v);
        BindCoreToggle(togSboxCacheFile, () => _config.CoreBasicItem?.EnableCacheFile4Sbox == true, static (c, v) => (c.CoreBasicItem ??= new()).EnableCacheFile4Sbox = v);
        BindCoreText(txtMuxConcurrency, () => _config.Mux4RayItem?.Concurrency?.ToString() ?? string.Empty, static (c, v) =>
        {
            if (int.TryParse(v, out var n) && n >= 0)
            {
                (c.Mux4RayItem ??= new()).Concurrency = n;
            }
        });
        BindCoreText(txtMuxXudpConcurrency, () => _config.Mux4RayItem?.XudpConcurrency?.ToString() ?? string.Empty, static (c, v) =>
        {
            if (int.TryParse(v, out var n) && n >= 0)
            {
                (c.Mux4RayItem ??= new()).XudpConcurrency = n;
            }
        });
        BindCoreText(txtSendThrough, () => _config.CoreBasicItem?.SendThrough ?? string.Empty, static (c, v) => (c.CoreBasicItem ??= new()).SendThrough = v);
    }

    private void BindImmediateToggle(ToggleSwitch control, Func<bool> get, Action<Config, bool> set,
        Func<Task>? afterSave = null)
    {
        void Load() => control.IsChecked = get();
        _loaders.Add(Load);
        control.IsCheckedChanged += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            var target = control.IsChecked == true;
            if (!_loadingConfig && (get() != target || _settings.IsPending(control)))
            {
                await SaveImmediateAsync(control, c => set(c, target), Load, afterSave);
            }
        });
    }

    private void BindImmediateNumber(TextBox control, Func<int> get, Action<Config, int> set, int minimum = 1)
    {
        BindImmediateText(control, () => get().ToString(), (c, value) => set(c, int.Parse(value)),
            validate: value => int.TryParse(value, out var number) && number >= minimum);
    }

    private void BindImmediateText(TextBox control, Func<string?> get, Action<Config, string> set,
        bool allowEmpty = false, Func<string, bool>? validate = null)
    {
        void Load() => control.Text = get() ?? string.Empty;
        _loaders.Add(Load);
        control.LostFocus += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            var raw = control.Text?.Trim() ?? string.Empty;
            if (_loadingConfig || (!_settings.IsPending(control) && raw == (get() ?? string.Empty)))
            {
                return;
            }
            if ((!allowEmpty && raw.Length == 0) || validate?.Invoke(raw) == false)
            {
                Load();
                return;
            }
            await SaveImmediateAsync(control, c => set(c, raw), () =>
            {
                if (control.Text?.Trim() == raw)
                {
                    Load();
                }
            });
        });
    }

    private void BindCoreToggle(ToggleSwitch control, Func<bool> get, Action<Config, bool> set)
    {
        _coreLoaders.Add(() => control.IsChecked = get());
        control.IsCheckedChanged += (_, _) => Stage(control, control.IsChecked == true, set);
    }

    private void BindCoreText(TextBox control, Func<string> get, Action<Config, string> set)
    {
        _coreLoaders.Add(() => control.Text = get());
        control.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBox.TextProperty)
            {
                Stage(control, control.Text?.Trim() ?? string.Empty, set);
            }
        };
    }

    private void BindCoreCombo<T>(ComboBox control, Func<T?> get, Action<Config, T> set)
    {
        _coreLoaders.Add(() => control.SelectedItem = get());
        control.SelectionChanged += (_, _) =>
        {
            if (control.SelectedItem is T value)
            {
                Stage(control, value, set);
            }
        };
    }

    private void Stage<T>(Control control, T value, Action<Config, T> set)
    {
        if (!_loadingConfig)
        {
            _settings.Stage(control.Name!, value, set);
            SetCoreDirty(true);
        }
    }

    #endregion

    private int _activeCategoryIndex;

    private bool IsRowSupportedOnCurrentPlatform(Border row)
        => Utils.IsWindows() || (row != rowHotkeys && row != rowRebootAdmin && row != rowUwpLoopback);

    private void BeginLoadSystemFonts()
    {
        if (_systemFontsLoading || SystemFontNames.IsValueCreated)
        {
            if (SystemFontNames.IsValueCreated)
            {
                ApplyLoadedSystemFonts(SystemFontNames.Value);
            }
            return;
        }
        _systemFontsLoading = true;
        _ = Task.Run(() =>
        {
            try
            {
                var names = SystemFontNames.Value;
                Dispatcher.UIThread.Post(() => ApplyLoadedSystemFonts(names));
            }
            catch
            {
                // Headless environments without font enumeration fall back to system default only.
            }
            finally
            {
                _systemFontsLoading = false;
            }
        });
    }

    private void ApplyLoadedSystemFonts(string[] names)
    {
        _fontFamilies = CreateFontFamilies(names);
        var current = _config.UiItem.CurrentFontFamily ?? string.Empty;
        var prevLoading = _loadingConfig;
        _loadingConfig = true;
        try
        {
            cmbFontFamily.ItemsSource = _fontFamilies;
            cmbFontFamily.SelectedItem = _fontFamilies.FirstOrDefault(x => string.Equals(x.Value, current, StringComparison.OrdinalIgnoreCase))
                ?? _fontFamilies[0];
        }
        finally
        {
            _loadingConfig = prevLoading;
        }
    }

    public void SelectCategory(int index)
    {
        _activeCategoryIndex = index;
        _searchTimer.Stop();
        if (!string.IsNullOrWhiteSpace(txtSettingsSearch?.Text))
        {
            txtSettingsSearch.Text = string.Empty;
        }

        Button[] buttons = [btnTabSubs, btnTabV2Flux, btnTabApp, btnTabUi, btnTabSystem, btnTabTun, btnTabCore, btnTabDns, btnTabSpeed, btnTabCores];
        Control[] pages = [pageSubs, pageV2Flux, pageApp, pageUi, pageSystem, pageTun, pageCore, pageDns, pageSpeed, pageCores];

        for (var i = 0; i < buttons.Length; i++)
        {
            buttons[i].Classes.Set("active", i == index);
            pages[i].IsVisible = i == index;
            foreach (var row in pages[i].GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("v2f-s-row")))
            {
                row.IsVisible = IsRowSupportedOnCurrentPlatform(row);
            }
        }
    }

    private void ApplySettingsSearch()
    {
        var query = txtSettingsSearch.Text?.Trim() ?? string.Empty;
        Button[] buttons = [btnTabSubs, btnTabV2Flux, btnTabApp, btnTabUi, btnTabSystem, btnTabTun, btnTabCore, btnTabDns, btnTabSpeed, btnTabCores];
        Control[] pages = [pageSubs, pageV2Flux, pageApp, pageUi, pageSystem, pageTun, pageCore, pageDns, pageSpeed, pageCores];

        if (string.IsNullOrEmpty(query))
        {
            for (var i = 0; i < pages.Length; i++)
            {
                buttons[i].Classes.Set("active", i == _activeCategoryIndex);
                pages[i].IsVisible = i == _activeCategoryIndex;
                foreach (var row in pages[i].GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("v2f-s-row")))
                {
                    row.IsVisible = IsRowSupportedOnCurrentPlatform(row);
                }
            }
            return;
        }

        for (var i = 0; i < pages.Length; i++)
        {
            var rows = pages[i].GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("v2f-s-row")).ToList();
            var anyMatch = false;
            foreach (var row in rows)
            {
                if (!IsRowSupportedOnCurrentPlatform(row))
                {
                    row.IsVisible = false;
                    continue;
                }
                var matched = row.GetLogicalDescendants()
                    .OfType<TextBlock>()
                    .Any(tb => tb.Text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true);
                row.IsVisible = matched;
                if (matched)
                {
                    anyMatch = true;
                }
            }
            pages[i].IsVisible = anyMatch;
            buttons[i].Classes.Set("active", anyMatch);
        }
    }

    private void CompleteCoreReloadStatus()
    {
        _settings.EndReload();
        if (!HasPendingCoreChanges)
        {
            var applied = Loc.Get("V2F_SettingsApplied");
            txtStatus.Text = applied;
            NoticeManager.Instance.SendMessageAndEnqueue(applied);
        }
    }

    private void SetDefaultSubMode(string mode)
    {
        _selectedDefaultSubMode = mode;
        btnModeV2Flux.Classes.Set("active", mode == "v2flux");
        btnModeV2RayN.Classes.Set("active", mode == "v2rayn");
        btnModeAsk.Classes.Set("active", mode == "ask");
    }

    private async Task SetDefaultSubModeAsync(string mode)
    {
        if (_selectedDefaultSubMode == mode)
        {
            return;
        }
        SetDefaultSubMode(mode);
        await SaveImmediateAsync(btnModeV2Flux, c => c.V2FluxItem.DefaultSubscriptionMode = mode,
            () => SetDefaultSubMode(_config.V2FluxItem.DefaultSubscriptionMode ?? "v2flux"));
    }

    private void SetCoreDirty(bool dirty)
    {
        HasPendingCoreChanges = dirty;
        btnSaveSettings.Classes.Set("v2f-btn-accent", dirty);
        btnSaveSettings.Classes.Set("v2f-btn-ghost", !dirty);
        btnSaveSettings.IsEnabled = dirty && !_savingCore;
        btnSaveSettings.Content = dirty
            ? Loc.Get("V2F_ApplyRestart")
            : Loc.Get("V2F_S209");
        btnDiscardCoreChanges.IsVisible = dirty;
        if (dirty)
        {
            txtStatus.Text = Loc.Get("V2F_PendingCore");
        }
    }

    private async Task SaveImmediateAsync(Control source, Action<Config> edit, Action restore, Func<Task>? afterSave = null)
    {
        try
        {
            var saved = await _settings.SaveImmediateAsync(source, edit, afterSave);
            if (saved is null)
            {
                return;
            }
            if (saved == false)
            {
                _loadingConfig = true;
                try
                {
                    restore();
                }
                finally
                {
                    _loadingConfig = false;
                }
                txtStatus.Text = Loc.Get("V2F_SaveError");
                return;
            }
            if (!HasPendingCoreChanges)
            {
                txtStatus.Text = Loc.Get("V2F_Applied");
            }
        }
        catch (Exception ex)
        {
            txtStatus.Text = Loc.Format("V2F_Error", ex.GetType().Name);
        }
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
            if (string.IsNullOrEmpty(sub.Id))
            {
                continue;
            }
            _subRows.Add(new SettingsSubRow(sub));
        }
        txtNoSubs.IsVisible = _subRows.Count == 0;
    }

    private void EditSubRow_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (sender is Button { Tag: SubItem sub })
        {
            await AddOrEditSubAsync(sub);
        }
    });

    private async Task AddOrEditSubAsync(SubItem? existing)
    {
        if (ViewModel is null)
        {
            return;
        }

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

    private void LoadFromConfig(bool coreOnly = false)
    {
        _loadingConfig = true;
        try
        {
            if (!coreOnly)
            {
                foreach (var load in _loaders)
                {
                    load();
                }
            }
            foreach (var load in _coreLoaders)
            {
                load();
            }

            // pageCores
            _coreTypeRows.Clear();
            foreach (var cfgType in ConfigurableConfigTypes)
            {
                var entry = _config.CoreTypeItem?.FirstOrDefault(x => x.ConfigType == cfgType);
                var cur = entry?.CoreType.ToString() ?? nameof(ECoreType.Xray);
                if (!CoreOptions.Contains(cur)) cur = nameof(ECoreType.Xray);
                _coreTypeRows.Add(new CoreTypeRow(cfgType, cur, CoreOptions, selected =>
                {
                    if (!_loadingConfig && Enum.TryParse<ECoreType>(selected, out var core))
                    {
                        _settings.StageCoreType(cfgType, core);
                        SetCoreDirty(true);
                    }
                }));
            }
        }
        finally
        {
            _loadingConfig = false;
        }
    }

    internal async Task<bool> TryLeaveAsync(Func<Task<bool>> confirm)
    {
        if (_savingCore)
        {
            return false;
        }
        return !HasPendingCoreChanges || (await confirm() && await SaveCoreSettingsAsync());
    }

    private string? ValidateCoreInputs()
    {
        var portRaw = txtLocalPort.Text?.Trim() ?? string.Empty;
        if (!int.TryParse(portRaw, out var port) || port is <= 0 or >= 65536)
        {
            return Loc.Format("V2F_InvalidCoreNumber", "Local Port (1–65535)");
        }
        var muxRaw = txtMuxConcurrency.Text?.Trim() ?? string.Empty;
        if (muxRaw.Length > 0 && (!int.TryParse(muxRaw, out var mux) || mux < 0))
        {
            return Loc.Format("V2F_InvalidCoreNumber", "Mux Concurrency (>= 0)");
        }
        var xudpRaw = txtMuxXudpConcurrency.Text?.Trim() ?? string.Empty;
        if (xudpRaw.Length > 0 && (!int.TryParse(xudpRaw, out var xudp) || xudp < 0))
        {
            return Loc.Format("V2F_InvalidCoreNumber", "Mux XUDP Concurrency (>= 0)");
        }
        return null;
    }

    public async Task<bool> SaveCoreSettingsAsync()
    {
        if (_savingCore || !HasPendingCoreChanges)
        {
            return !_savingCore;
        }
        if (ValidateCoreInputs() is { } validationError)
        {
            txtStatus.Text = validationError;
            NoticeManager.Instance.SendMessageEx(validationError);
            return false;
        }
        _savingCore = true;
        btnSaveSettings.IsEnabled = false;
        btnDiscardCoreChanges.IsEnabled = false;
        txtStatus.Text = string.Empty;
        try
        {
            if (!await _settings.SaveCoreAsync())
            {
                txtStatus.Text = Loc.Get("V2F_WriteError");
                return false;
            }

            SetCoreDirty(_settings.HasChanges);
            if (HasPendingCoreChanges)
            {
                return false;
            }
            TrafficVisibilityChanged?.Invoke();
            await StatisticsManager.Instance.Reconfigure(_config);
            var coresActive = ConnectionService.Instance.IsManagedCoreRunning || StatusBarViewModel.Instance.EnableTun;
            if (!coresActive)
            {
                _settings.EndReload();
                var savedReady = Loc.Get("V2F_SettingsSavedReady");
                txtStatus.Text = savedReady;
                NoticeManager.Instance.SendMessageAndEnqueue(savedReady);
                return true;
            }

            var generation = _settings.BeginReload(StatusBarViewModel.Instance.IsHealthBusy);
            txtStatus.Text = Loc.Get("V2F_Restarting");
            NoticeManager.Instance.SendMessageAndEnqueue(Loc.Get("V2F_SavedNotice"));
            DispatcherTimer.RunOnce(() =>
            {
                if (_settings.CanComplete(generation) && !StatusBarViewModel.Instance.IsHealthBusy)
                {
                    CompleteCoreReloadStatus();
                }
            }, TimeSpan.FromSeconds(6));
            return true;
        }
        catch (Exception ex)
        {
            txtStatus.Text = Loc.Format("V2F_Error", ex.GetType().Name);
            return false;
        }
        finally
        {
            _savingCore = false;
            btnDiscardCoreChanges.IsEnabled = true;
            btnSaveSettings.IsEnabled = HasPendingCoreChanges;
        }
    }

    private void ApplySettingsKillSwitchModeVisual(KillSwitchMode mode)
    {
        btnSettingsKsOff.Classes.Set("active", mode == KillSwitchMode.Off);
        btnSettingsKsTunnel.Classes.Set("active", mode == KillSwitchMode.TunnelOnly);
        btnSettingsKsStrict.Classes.Set("active", mode == KillSwitchMode.Strict);
        var desc = mode switch
        {
            KillSwitchMode.Strict => Loc.Get("V2F_KsModeStrictDesc"),
            KillSwitchMode.TunnelOnly => Loc.Get("V2F_KsModeTunnelDesc"),
            _ => Loc.Get("V2F_KsModeOffDesc"),
        };
        txtKsModeDesc.Text = desc;
        txtKsSummary.Text = desc;
    }
}
