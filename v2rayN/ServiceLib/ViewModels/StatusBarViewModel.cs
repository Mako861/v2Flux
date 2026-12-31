using ServiceLib.V2Flux;
using ServiceLib.V2Flux.Application;
using ServiceLib.V2Flux.Runtime;

namespace ServiceLib.ViewModels;

public partial class StatusBarViewModel : MyReactiveObject
{
    public Interaction<string, RxVoid> SetClipboardDataInteraction { get; } = new();
    public Interaction<RxVoid, string?> PasswordInputInteraction { get; } = new();
    public Interaction<RxVoid, RxVoid> DispatcherRefreshIconInteraction { get; } = new();
    public EventChannel<bool> SubscriptionsUpdateRequested { get; } = new();
    public EventChannel<bool?> ShowHideWindowRequested { get; } = new();

    private static readonly Lazy<StatusBarViewModel> _instance = new(() => new());
    public static StatusBarViewModel Instance => _instance.Value;

    public EventChannel<RxVoid> ReloadRequested { get; } = new();
    public EventChannel<RxVoid> AddServerViaScanRequested { get; } = new();
    public EventChannel<RxVoid> AddServerViaClipboardRequested { get; } = new();

    #region ObservableCollection

    public BulkObservableCollection<RoutingItem> RoutingItems { get; } = [];

    [Reactive]
    public partial RoutingItem SelectedRouting { get; set; }

    public const string V2FluxRoutingGlobalId = "v2flux:global";
    public const string V2FluxRoutingRulesId = "v2flux:rules";
    private readonly SemaphoreSlim _routingRefreshLock = new(1, 1);
    private readonly SemaphoreSlim _routingChangeLock = new(1, 1);
    private bool _updatingRoutings;

    [Reactive]
    public partial bool IsV2FluxRoutingMode { get; set; }

    [Reactive]
    public partial bool IsV2FluxGlobalMode { get; set; }

    #endregion ObservableCollection

    public ReactiveCommand<RxVoid, RxVoid> AddServerViaClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> AddServerViaScanCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUpdateCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SubUpdateViaProxyCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> CopyProxyCmdToClipboardCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> NotifyLeftClickCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ShowWindowCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> HideWindowCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleKillSwitchCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ToggleV2FluxRoutingModeCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> ExportDiagnosticLogCmd { get; }

    #region System Proxy

    [Reactive]
    public partial bool BlSystemProxyClear { get; set; }

    [Reactive]
    public partial bool BlSystemProxySet { get; set; }

    [Reactive]
    public partial bool BlSystemProxyNothing { get; set; }

    [Reactive]
    public partial bool BlSystemProxyPac { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> SystemProxyClearCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxySetCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxyNothingCmd { get; }
    public ReactiveCommand<RxVoid, RxVoid> SystemProxyPacCmd { get; }

    [Reactive]
    public partial int SystemProxySelected { get; set; }

    [Reactive]
    public partial bool BlSystemProxyPacVisible { get; set; }

    [Reactive]
    public partial bool BlSystemProxyVisible { get; set; }

    #endregion System Proxy

    #region UI

    [Reactive]
    public partial string InboundDisplay { get; set; }

    [Reactive]
    public partial string InboundLanDisplay { get; set; }

    [Reactive]
    public partial string RunningServerDisplay { get; set; }

    [Reactive]
    public partial string RunningServerToolTipText { get; set; }

    [Reactive]
    public partial string RunningInfoDisplay { get; set; }

    [Reactive]
    public partial string SpeedProxyDisplay { get; set; }

    [Reactive]
    public partial string SpeedDirectDisplay { get; set; }

    [Reactive]
    public partial bool EnableTun { get; set; }

    [Reactive]
    public partial bool BlIsNonWindows { get; set; }

    private bool _suppressTunChange;
    private readonly TunTransitionCoordinator _tunTransitions;
    public long TunIntentRevision => _tunTransitions.Revision;

    public bool TunPreflightReady => _tunTransitions.PreflightReady;

    public Interaction<string, bool> ShowYesNoInteraction { get; } = new();

    [Reactive]
    public partial string HealthText { get; set; }

    [Reactive]
    public partial ClientHealthState HealthState { get; set; }

    [Reactive]
    public partial string HealthTooltip { get; set; }

    [Reactive]
    public partial string HealthTitle { get; set; }

    [Reactive]
    public partial string HealthDetail { get; set; }

    [Reactive]
    public partial bool IsHealthBusy { get; set; }

    [Reactive]
    public partial string HealthBusyDetail { get; set; }

    private int _healthBusyCount;

    private void BeginHealthBusy(string detail)
    {
        _healthBusyCount++;
        HealthBusyDetail = detail;
        IsHealthBusy = true;
    }

    private void EndHealthBusy()
    {
        if (--_healthBusyCount == 0)
        {
            IsHealthBusy = false;
            RefreshHealth();
        }
    }

    [Reactive]
    public partial bool KillSwitchOn { get; set; }

    [Reactive]
    public partial string KillSwitchText { get; set; }

    public const string KillSwitchTooltipText = "Kill Switch: при сбое ядер или TUN блокирует прямой выход трафика (Windows WFP, Linux nftables). Снятие – переключателем; при закрытии приложения снимается автоматически.";

    public string KillSwitchTooltip => KillSwitchTooltipText;

    #endregion UI

    public StatusBarViewModel()
    {
        _config = ConfigTextHandler.Config;
        SelectedRouting = new();
        RunningServerToolTipText = GetRunningServerToolTipText("-");
        BlSystemProxyPacVisible = Utils.IsWindows();
        BlSystemProxyVisible = false;
        BlIsNonWindows = Utils.IsNonWindows();
        _config.V2FluxItem ??= new();
        HealthState = ClientHealthState.Info;
        HealthText = "ℹ️ Проверка состояния клиента…";
        HealthTooltip = "Проверяем состояние TUN, ядер и Kill Switch.";
        HealthTitle = "Проверка состояния клиента…";
        HealthDetail = HealthTooltip;
        HealthBusyDetail = "Применяем изменения…";
        _config.SystemProxyItem.SysProxyType = ESysProxyType.ForcedClear;
        KillSwitchOn = V2FluxHost.Guard.KillSwitchEnabled;
        RefreshKillSwitchStatus();

        _config.TunModeItem ??= new();
        // Mirror the persisted switch position. Never erase ON merely because
        // the process is not privileged yet: startup asks for UAC/sudo itself.
        EnableTun = _config.TunModeItem.EnableTun;
        _tunTransitions = new(
            _config,
            EnableTun,
            SetTunUi,
            BeginHealthBusy,
            detail => HealthBusyDetail = detail,
            EndHealthBusy,
            () => ReloadRequested.Publish(),
            NoticeManager.Instance.SendMessageEx,
            async message => await ShowYesNoInteraction.HandleSafe(message),
            RequestPrivilegesAsync,
            () => ConnectionService.Instance.DisconnectAsync(),
            () => ConnectionService.Instance.GetSnapshot().PairAlive,
            ConfigTextHandler.SaveConfig);

        #region WhenAnyValue && ReactiveCommand

        this.WhenAnyValue(x => x.SelectedRouting)
            .Where(y => y != null && !y.Remarks.IsNullOrEmpty())
            .SubscribeAsync(async selected => await RoutingSelectedChangedAsync(selected));

        SystemProxySelected = (int)_config.SystemProxyItem.SysProxyType;
        this.WhenAnyValue(x => x.SystemProxySelected)
            .Where(y => y >= 0)
            .SubscribeAsync(async _ => await DoSystemProxySelected());

        this.WhenAnyValue(x => x.EnableTun)
            .Skip(1)
            .Where(_ => !_suppressTunChange)
            .Do(desired => _tunTransitions.RequestIntent(desired))
            .SubscribeAsync(async _ => await DoEnableTun());

        CopyProxyCmdToClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await CopyProxyCmdToClipboard();
        });

        NotifyLeftClickCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(null);
            await Task.CompletedTask;
        });
        ShowWindowCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(true);
            await Task.CompletedTask;
        });
        HideWindowCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            ShowHideWindowRequested.Publish(false);
            await Task.CompletedTask;
        });
        ToggleKillSwitchCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var target = !GuardSwitch.Read(V2FluxHost.Guard).On;
            var change = await V2FluxHost.Guard.SetKillSwitchAsync(target);
            RefreshKillSwitchStatus();
            RefreshHealth();
            if (!change.Success)
            {
                return; // GuardCoordinator already reported the failure.
            }
            if (KillSwitchOn)
            {
                NoticeManager.Instance.SendMessageEx("Kill Switch активен: при сбое ядер/TUN прямой выход блокируется. Снятие – переключателем на главном экране или в трее.");
            }
            else
            {
                NoticeManager.Instance.SendMessageEx("Kill Switch снят. Настройка сохранена; работающий VPN не перезапускался.");
            }
        });
        ToggleV2FluxRoutingModeCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            var next = IsV2FluxGlobalMode ? "rule" : "global";
            await SetV2FluxRoutingModeAsync(next);
        });
        ExportDiagnosticLogCmd = ReactiveCommand.CreateFromTask(ExportDiagnosticLog);

        AddServerViaClipboardCmd = ReactiveCommand.CreateFromTask(async () =>
            {
                await AddServerViaClipboard();
            });
        AddServerViaScanCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await AddServerViaScan();
        });
        SubUpdateCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(false);
        });
        SubUpdateViaProxyCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await UpdateSubscriptionProcess(true);
        });

        //System proxy
        SystemProxyClearCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.ForcedClear);
        });
        SystemProxySetCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.ForcedChange);
        });
        SystemProxyNothingCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.Unchanged);
        });
        SystemProxyPacCmd = ReactiveCommand.CreateFromTask(async () =>
        {
            await SetListenerType(ESysProxyType.Pac);
        });

        #endregion WhenAnyValue && ReactiveCommand

        #region AppEvents

        ConnectionService.Instance.Changed
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(_ =>
            {
                RefreshKillSwitchStatus();
                RefreshHealth();
                return ValueTask.CompletedTask;
            });

        AppEvents.DispatcherStatisticsRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async result => await UpdateStatistics(result));

        AppEvents.SysProxyChangeRequested
            .AsObservable()
            .ObserveOn(RxSchedulers.MainThreadScheduler)
            .SubscribeAsync(async result => await SetListenerType(result));

        #endregion AppEvents

        // v2Flux: observe asynchronous startup failures.
        _ = InitializeSafelyAsync();
    }

    private async Task InitializeSafelyAsync()
    {
        try
        {
            await Init();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("Status bar initialization failed", ex);
        }
    }

    private async Task Init()
    {
        RefreshHealth();
        await ConfigDbHandler.InitBuiltinRouting();
        await RefreshRoutingsMenu();
        await InboundDisplayStatus();
        await SysProxyHandler.UpdateSysProxy(_config, true);
        await ConfigTextHandler.SaveConfig();
        // The view refreshes its icon on initialization; interaction handlers are not registered yet.
        await ChangeSystemProxyAsync(_config.SystemProxyItem.SysProxyType, false);
        if (KillSwitchOn)
        {
            NoticeManager.Instance.SendMessageEx("Kill Switch активен: при сбое ядер/TUN прямой выход блокируется. Снять: переключатель в статус-баре или трее.");
        }
    }

    private async Task CopyProxyCmdToClipboard()
    {
        var cmd = Utils.IsWindows() ? "set" : "export";
        var address = $"{Global.Loopback}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}";

        var sb = new StringBuilder();
        sb.AppendLine($"{cmd} http_proxy={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} https_proxy={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} all_proxy={Global.Socks5Protocol}{address}");
        sb.AppendLine("");
        sb.AppendLine($"{cmd} HTTP_PROXY={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} HTTPS_PROXY={Global.HttpProtocol}{address}");
        sb.AppendLine($"{cmd} ALL_PROXY={Global.Socks5Protocol}{address}");

        if (Utils.IsWindows())
        {
            // The CMD "set" lines above are harmless in PowerShell, so both shells can use the same clipboard text.
            // Environment variable names are case-insensitive on Windows, so the lowercase names are enough.
            sb.AppendLine("");
            sb.AppendLine($"$env:http_proxy=\"{Global.HttpProtocol}{address}\"");
            sb.AppendLine($"$env:https_proxy=\"{Global.HttpProtocol}{address}\"");
            sb.AppendLine($"$env:all_proxy=\"{Global.Socks5Protocol}{address}\"");
        }

        await SetClipboardDataInteraction.HandleSafe(sb.ToString());
    }

    private async Task AddServerViaClipboard()
    {
        AddServerViaClipboardRequested.Publish();
        await Task.Delay(1000);
    }

    private async Task AddServerViaScan()
    {
        AddServerViaScanRequested.Publish();
        await Task.Delay(1000);
    }

    private async Task UpdateSubscriptionProcess(bool blProxy)
    {
        SubscriptionsUpdateRequested.Publish(blProxy);
        await Task.Delay(1000);
    }

    public async Task RefreshServersBiz()
    {
        //display running server
        var running = await ConfigTextHandler.GetDefaultServer();
        if (running != null)
        {
            RunningServerDisplay = running.GetSummary();
            RunningServerToolTipText = GetRunningServerToolTipText(RunningServerDisplay);
        }
        else
        {
            RunningServerDisplay = "Профиль не выбран";
            RunningServerToolTipText = GetRunningServerToolTipText(RunningServerDisplay);
        }
        await RefreshRoutingsMenu();
    }

    private string GetRunningServerToolTipText(string serverInfo)
    {
        return serverInfo;
    }

    public async Task<AvailabilityCheckResult?> TestServerAvailability(string? expectedProfileId = null, long? expectedGeneration = null)
    {
        var connections = ConnectionService.Instance;
        var generation = expectedGeneration ?? connections.Generation;
        var item = await ConfigTextHandler.GetDefaultServer();
        if (item == null)
        {
            return null;
        }

        bool IsProfileCurrent() => (expectedProfileId is null || item.IndexId == expectedProfileId)
            && connections.CanProbe(item, generation);
        if (!IsProfileCurrent())
        {
            return null;
        }
        var availability = connections.Availability;
        var revision = availability.Begin();
        bool IsLatestProbe() => availability.IsLatest(revision);
        bool IsCurrent() => IsLatestProbe() && IsProfileCurrent();

        await TestServerAvailabilitySub(ResUI.Speedtesting, IsCurrent);

        var result = await Task.Run(() => ConnectionHandler.RunAvailabilityCheck(IsCurrent));
        var sample = new AvailabilitySample(item.IndexId, generation, DateTimeOffset.UtcNow, result);
        if (!IsCurrent() || !availability.TryRecord(revision, sample, connections.Generation))
        {
            await TestServerAvailabilitySub(string.Empty, IsLatestProbe);
            return null;
        }
        var msg = string.Format(ResUI.TestMeOutput, result.Time, result.Ip);

        var ip = result.GetValidIp();
        if (ip.IsNotEmpty())
        {
            ProfileExManager.Instance.SetTestIpInfo(item.IndexId, ip);
        }
        if (result.Time > 0)
        {
            ProfileExManager.Instance.SetTestDelay(item.IndexId, result.Time);
        }

        NoticeManager.Instance.SendMessageEx(msg);
        await TestServerAvailabilitySub(msg, IsCurrent);
        return result;
    }

    private async Task TestServerAvailabilitySub(string msg, Func<bool>? stillCurrent = null)
    {
        RxSchedulers.MainThreadScheduler.Schedule(() =>
        {
            if (stillCurrent?.Invoke() != false) _ = TestServerAvailabilityResult(msg);
        });
        await Task.CompletedTask;
    }

    public async Task TestServerAvailabilityResult(string msg)
    {
        RunningInfoDisplay = msg;
        await Task.CompletedTask;
    }

    #region System proxy and Routings

    private async Task SetListenerType(ESysProxyType type)
    {
        if (_config.SystemProxyItem.SysProxyType == type)
        {
            return;
        }
        _config.SystemProxyItem.SysProxyType = type;
        await ChangeSystemProxyAsync(type, true);
        NoticeManager.Instance.SendMessageEx($"{ResUI.TipChangeSystemProxy} - {_config.SystemProxyItem.SysProxyType}");

        SystemProxySelected = (int)_config.SystemProxyItem.SysProxyType;
        await ConfigTextHandler.SaveConfig();
    }

    public async Task ChangeSystemProxyAsync(ESysProxyType type, bool blChange)
    {
        await SysProxyHandler.UpdateSysProxy(_config, false);

        BlSystemProxyClear = type == ESysProxyType.ForcedClear;
        BlSystemProxySet = type == ESysProxyType.ForcedChange;
        BlSystemProxyNothing = type == ESysProxyType.Unchanged;
        BlSystemProxyPac = type == ESysProxyType.Pac;

        if (blChange)
        {
            await DispatcherRefreshIconInteraction.HandleSafe(RxVoid.Default);
        }
    }

    public async Task RefreshRoutingsMenu()
    {
        // Serialize refreshes: a profile switch can issue this twice, and the
        // older DB query must not overwrite the newer selector state.
        await _routingRefreshLock.WaitAsync();
        try
        {
            var profile = await ConfigTextHandler.GetDefaultServer();
            var managed = ManagedProfilePolicy.IsManagedProfile(profile);
            if (managed)
            {
                _config.V2FluxItem ??= new();
                var mode = _config.V2FluxItem.RoutingMode?.ToLowerInvariant();
                var global = new RoutingItem
                {
                    Id = V2FluxRoutingGlobalId,
                    Remarks = "Global",
                    IsActive = mode == "global",
                    RuleNum = 0,
                };
                var rules = new RoutingItem
                {
                    Id = V2FluxRoutingRulesId,
                    Remarks = "Rules",
                    IsActive = mode != "global",
                    RuleNum = 1,
                };
                _updatingRoutings = true;
                try
                {
                    RoutingItems.ReplaceRange([global, rules]);
                    SelectedRouting = global.IsActive ? global : rules;
                    IsV2FluxRoutingMode = true;
                    IsV2FluxGlobalMode = global.IsActive;
                }
                finally
                {
                    _updatingRoutings = false;
                }
                return;
            }

            var routings = await ConfigDbQuery.RoutingItems();
            _updatingRoutings = true;
            try
            {
                RoutingItems.ReplaceRange(routings);
                SelectedRouting = routings.FirstOrDefault(t => t.IsActive == true);
                IsV2FluxRoutingMode = false;
                IsV2FluxGlobalMode = false;
            }
            finally
            {
                _updatingRoutings = false;
            }
        }
        finally
        {
            _routingRefreshLock.Release();
        }
    }

    public async Task SetV2FluxRoutingModeAsync(string mode)
    {
        var targetId = string.Equals(mode, "global", StringComparison.OrdinalIgnoreCase)
            ? V2FluxRoutingGlobalId
            : V2FluxRoutingRulesId;
        var match = RoutingItems.FirstOrDefault(x => x.Id == targetId);
        if (match is null)
        {
            await RefreshRoutingsMenu();
            match = RoutingItems.FirstOrDefault(x => x.Id == targetId);
        }
        if (match is null)
        {
            return;
        }

        SelectedRouting = match;
        IsV2FluxRoutingMode = true;
        IsV2FluxGlobalMode = targetId == V2FluxRoutingGlobalId;
        await RoutingSelectedChangedAsync(match);
    }

    private async Task RoutingSelectedChangedAsync(RoutingItem selected)
    {
        if (_updatingRoutings || selected == null)
        {
            return;
        }

        await _routingChangeLock.WaitAsync();
        BeginHealthBusy("Применяем режим маршрутизации…");
        try
        {
            if (selected.Id is V2FluxRoutingGlobalId or V2FluxRoutingRulesId)
            {
                var mode = selected.Id == V2FluxRoutingGlobalId ? "global" : "rule";
                var change = (await ConnectionService.Instance.ApplyRoutingAsync(mode)).Outcome;
                if (change == ConnectionOutcome.Unchanged)
                {
                    return;
                }
                if (change == ConnectionOutcome.SaveFailed)
                {
                    if (ReferenceEquals(SelectedRouting, selected)) await RefreshRoutingsMenu();
                    NoticeManager.Instance.SendMessageEx("Не удалось сохранить режим маршрутизации.");
                    return;
                }
                var modeText = mode == "global"
                    ? "v2Flux: Global – трафик через Xray, кроме системных исключений и правил Global (RU по умолчанию – напрямую)."
                    : "v2Flux: Rules – правила из подписки.";
                IsV2FluxRoutingMode = true;
                IsV2FluxGlobalMode = mode == "global";
                if (change == ConnectionOutcome.Applied) modeText += " Применено без перезапуска ядер.";
                NoticeManager.Instance.SendMessageEx(modeText);
                if (change == ConnectionOutcome.ReloadRequired) ReloadRequested.Publish();
                await DispatcherRefreshIconInteraction.HandleSafe(RxVoid.Default);
                return;
            }

            var item = await ConfigDbQuery.GetRoutingItem(selected.Id);
            if (item is null)
            {
                return;
            }

            if (await ConfigDbHandler.SetDefaultRouting(item) == 0)
            {
                NoticeManager.Instance.SendMessageEx(ResUI.TipChangeRouting);
                ReloadRequested.Publish();
                await DispatcherRefreshIconInteraction.HandleSafe(RxVoid.Default);
            }
        }
        finally
        {
            EndHealthBusy();
            _routingChangeLock.Release();
        }
    }

    private async Task DoSystemProxySelected()
    {
        if (_config.SystemProxyItem.SysProxyType == (ESysProxyType)SystemProxySelected)
        {
            return;
        }
        await SetListenerType((ESysProxyType)SystemProxySelected);
    }

    private async Task DoEnableTun()
    {
        await _tunTransitions.RunTransitionLoopAsync();
    }

    public bool CanReloadExistingTunnel(long expectedRevision)
        => _tunTransitions.CanReloadExistingTunnel(expectedRevision);

    /// <summary>Request ON for explicit profile activation, unless a newer switch intent superseded it.</summary>
    public Task<bool> SetTunDesiredAsync(bool desired, long expectedRevision)
        => _tunTransitions.SetDesiredAsync(desired, expectedRevision);

    private void SetTunUi(bool value)
    {
        _suppressTunChange = true;
        try
        {
            EnableTun = value;
        }
        finally
        {
            _suppressTunChange = false;
        }
    }

    private async Task<TunActivationResult> RequestPrivilegesAsync()
    {
        if (TunActivation.HasPrivileges())
        {
            return TunActivationResult.Ready;
        }
        if (Utils.IsWindows())
        {
            NoticeManager.Instance.SendMessageEx("Для TUN нужны права администратора. Приложение запросит перезапуск с повышенными правами.");
            return await AppManager.Instance.RebootAsAdmin() ? TunActivationResult.Restarting : TunActivationResult.Denied;
        }
        var password = await PasswordInputInteraction.HandleSafe(RxVoid.Default);
        return password.IsNullOrEmpty() ? TunActivationResult.Denied : TunActivationResult.Ready;
    }

    public void MarkTunPreflightReady() => _tunTransitions.MarkPreflightReady();

    /// <summary>
    /// Startup restore for a persisted TUN=ON position. The profile itself is
    /// started by MainWindowViewModel.Reload(true) only after this returns true.
    /// Missing privileges are requested without rewriting the saved position:
    /// if elevation/sudo is cancelled the switch stays ON (pending) and the
    /// app keeps running; the next launch retries the restore.
    /// </summary>
    internal Task<TunActivationResult> EnsureStartupTunPrivilegesAsync()
        => _tunTransitions.EnsureStartupPrivilegesAsync();

    public void RefreshHealth()
    {
        var snapshot = ConnectionService.Instance.GetSnapshot(EnableTun, IsHealthBusy);
        var health = CoreHealth.Evaluate(snapshot);
        HealthState = health.State;
        HealthText = health.Text;
        HealthTooltip = health.Tooltip;

        // HealthText remains unchanged for existing consumers; the banner uses
        // an emoji-independent title and the existing actionable tooltip.
        var separator = HealthText.IndexOf(' ');
        HealthTitle = separator >= 0 ? HealthText[(separator + 1)..] : HealthText;
        HealthDetail = HealthTooltip;
    }

    public void RefreshKillSwitchStatus()
    {
        var state = GuardSwitch.Read(V2FluxHost.Guard);
        KillSwitchOn = state.On;
        KillSwitchText = state.Text;
    }

    private async Task ExportDiagnosticLog()
    {
        var result = await V2FluxHost.ConfigView.ExportDiagnosticLogAsync();
        if (result.Success && result.Data is string path)
        {
            NoticeManager.Instance.SendMessageEx($"Диагностический лог: {path}");
            return;
        }
        NoticeManager.Instance.SendMessageEx(result.Msg ?? "Не удалось создать диагностический лог.");
    }

    #endregion System proxy and Routings

    #region UI

    public async Task InboundDisplayStatus()
    {
        StringBuilder sb = new();
        sb.Append($"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}");
        if (_config.Inbound.First().SecondLocalPortEnabled)
        {
            sb.Append($",{AppManager.Instance.GetLocalPort(EInboundProtocol.socks2)}");
        }
        sb.Append(']');
        InboundDisplay = $"{ResUI.LabLocal}:{sb}";

        if (_config.Inbound.First().AllowLANConn)
        {
            var lan = _config.Inbound.First().NewPort4LAN
                ? $"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks3)}]"
                : $"[{EInboundProtocol.mixed}:{AppManager.Instance.GetLocalPort(EInboundProtocol.socks)}]";
            InboundLanDisplay = $"{ResUI.LabLAN}:{lan}";
        }
        else
        {
            InboundLanDisplay = $"{ResUI.LabLAN}:{Global.None}";
        }
        await Task.CompletedTask;
    }

    public async Task UpdateStatistics(ServerSpeedItem update)
    {
        if (!_config.GuiItem.DisplayRealTimeSpeed)
        {
            return;
        }

        try
        {
            if (AppManager.Instance.IsRunningCore(ECoreType.sing_box))
            {
                SpeedProxyDisplay = string.Format(ResUI.SpeedDisplayText, EInboundProtocol.mixed, Utils.HumanFy(update.ProxyUp), Utils.HumanFy(update.ProxyDown));
                SpeedDirectDisplay = string.Empty;
            }
            else
            {
                SpeedProxyDisplay = string.Format(ResUI.SpeedDisplayText, Global.ProxyTag, Utils.HumanFy(update.ProxyUp), Utils.HumanFy(update.ProxyDown));
                SpeedDirectDisplay = string.Format(ResUI.SpeedDisplayText, Global.DirectTag, Utils.HumanFy(update.DirectUp), Utils.HumanFy(update.DirectDown));
            }
        }
        catch
        {
        }
        await Task.CompletedTask;
    }

    #endregion UI
}
