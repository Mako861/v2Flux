#nullable enable
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ServiceLib.Manager;
using ServiceLib.V2Flux;
using V2Flux.Guard;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxMonitoringView : UserControl
{
    private Control? _logsView;
    private Control? _connectionsView;
    private Control? _proxiesView;
    private Func<Control>? _logsFactory;
    private Func<Control>? _connectionsFactory;
    private Func<Control>? _proxiesFactory;
    private ClashConnectionsViewModel? _connectionsVm;
    private NotifyCollectionChangedEventHandler? _connChangedHandler;
    private int _countUpdatePending;
    private bool _attached;
    private const string EyeOpenIconData = "M12 4.5C7 4.5 2.73 7.61 1 12c1.73 4.39 6 7.5 11 7.5s9.27-3.11 11-7.5c-1.73-4.39-6-7.5-11-7.5zM12 17c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5zm0-8c-1.66 0-3 1.34-3 3s1.34 3 3 3 3-1.34 3-3-1.34-3-3-3z";
    private const string EyeOffIconData = "M12 7c2.76 0 5 2.24 5 5 0 .65-.13 1.26-.36 1.83l2.92 2.92c1.51-1.26 2.7-2.89 3.43-4.75-1.73-4.39-6-7.5-11-7.5-1.4 0-2.74.25-3.98.7l2.16 2.16C10.74 7.13 11.35 7 12 7zM2 4.27l2.28 2.28.46.46C3.08 8.3 1.78 10.02 1 12c1.73 4.39 6 7.5 11 7.5 1.55 0 3.03-.3 4.38-.84l.42.42L19.73 22 21 20.73 3.27 3 2 4.27zM7.53 9.8l1.55 1.55c-.05.21-.08.43-.08.65 0 1.66 1.34 3 3 3 .22 0 .44-.03.65-.08l1.55 1.55c-.67.33-1.41.53-2.2.53-2.76 0-5-2.24-5-5 0-.79.2-1.53.53-2.2zm4.31-.78l3.15 3.15.02-.16c0-1.66-1.34-3-3-3l-.17.01z";

    private bool _windowVisible = true;
    private bool _memoryHidden;
    private int _memoryRefreshInFlight;
    private readonly DispatcherTimer _memoryTimer;
    private ProcessMemorySnapshot? _lastMemorySnapshot;

    public event Action? ExportDiagLogRequested;
    public event Action<int>? ActiveTabChanged;

    public int ActiveTabIndex { get; private set; }

    public V2FluxMonitoringView()
    {
        InitializeComponent();

        btnTabLogs.Click += (_, _) => SelectTab(0);
        btnTabConnections.Click += (_, _) => SelectTab(1);
        btnTabProxies.Click += (_, _) => SelectTab(2);
        btnExportDiag.Click += (_, _) => ExportDiagLogRequested?.Invoke();
        btnGuardStatus.Click += (_, _) => V2FluxUiAction.Dispatch(ShowGuardHitLogAsync);
        btnToggleMemory.Click += (_, _) => SetMemoryHidden(!_memoryHidden);
        _memoryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _memoryTimer.Tick += (_, _) => RequestMemoryRefresh();
        RefreshGuardIndicator();
        UpdateMemoryToggleVisual();
        RenderMemorySnapshot(null);
        Loc.Watch(this, () =>
        {
            RefreshGuardIndicator();
            UpdateMemoryToggleVisual();
            RenderMemorySnapshot(_memoryHidden ? null : _lastMemorySnapshot);
        });

        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            SubscribeConnections();
            UpdateCountImmediate();
            GuardRegistry.Default.Changed -= OnGuardStateChanged;
            GuardRegistry.Default.Changed += OnGuardStateChanged;
            GuardHitLog.Default.Changed -= OnGuardStateChanged;
            GuardHitLog.Default.Changed += OnGuardStateChanged;
            RefreshGuardIndicator();
            if (_windowVisible && !_memoryHidden)
            {
                _memoryTimer.Start();
                RequestMemoryRefresh();
            }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            _memoryTimer.Stop();
            UnsubscribeConnections();
            GuardRegistry.Default.Changed -= OnGuardStateChanged;
            GuardHitLog.Default.Changed -= OnGuardStateChanged;
        };
    }

    public void AttachViews(Control logsView, Control connectionsView, Control proxiesView, ClashConnectionsViewModel? connectionsVm)
    {
        _logsFactory = null;
        _connectionsFactory = null;
        _proxiesFactory = null;
        AttachViewsCore(logsView, connectionsView, proxiesView, connectionsVm);
    }

    public void AttachViewFactories(
        Func<Control> logsFactory,
        Func<Control> connectionsFactory,
        Func<Control> proxiesFactory,
        ClashConnectionsViewModel? connectionsVm)
    {
        _logsFactory = logsFactory;
        _connectionsFactory = connectionsFactory;
        _proxiesFactory = proxiesFactory;
        AttachViewsCore(null, null, null, connectionsVm);
    }

    private void AttachViewsCore(Control? logsView, Control? connectionsView, Control? proxiesView, ClashConnectionsViewModel? connectionsVm)
    {
        UnsubscribeConnections();

        _logsView = logsView;
        _connectionsView = connectionsView;
        _proxiesView = proxiesView;
        _connectionsVm = connectionsVm;

        if (_connectionsVm is not null)
        {
            UpdateCountImmediate();
            if (_attached)
            {
                SubscribeConnections();
            }
        }

        SelectTab(0);
    }

    private void SubscribeConnections()
    {
        if (_connectionsVm is null || _connChangedHandler is not null)
        {
            return;
        }
        _connChangedHandler = (_, _) => ScheduleCountUpdate();
        _connectionsVm.ConnectionItems.CollectionChanged += _connChangedHandler;
    }

    private void UnsubscribeConnections()
    {
        if (_connectionsVm is not null && _connChangedHandler is not null)
        {
            _connectionsVm.ConnectionItems.CollectionChanged -= _connChangedHandler;
            _connChangedHandler = null;
        }
    }

    private void UpdateCountImmediate()
    {
        if (_connectionsVm is not null)
        {
            txtConnCount.Text = _connectionsVm.ConnectionItems.Count.ToString();
        }
    }

    private void ScheduleCountUpdate()
    {
        if (!_attached || Interlocked.Exchange(ref _countUpdatePending, 1) != 0)
        {
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _countUpdatePending, 0);
            if (_attached)
            {
                UpdateCountImmediate();
            }
        });
    }

    public void SelectTab(int index)
    {
        var changed = ActiveTabIndex != index;
        ActiveTabIndex = index;

        btnTabLogs.Classes.Set("active", index == 0);
        btnTabConnections.Classes.Set("active", index == 1);
        btnTabProxies.Classes.Set("active", index == 2);

        monitoringHost.Content = index switch
        {
            1 => _connectionsView ??= _connectionsFactory?.Invoke(),
            2 => _proxiesView ??= _proxiesFactory?.Invoke(),
            _ => _logsView ??= _logsFactory?.Invoke()
        };

        if (changed)
        {
            ActiveTabChanged?.Invoke(index);
        }
    }

    public void SetWindowVisible(bool visible)
    {
        _windowVisible = visible;
        if (visible && _attached && !_memoryHidden)
        {
            _memoryTimer.Start();
            RequestMemoryRefresh();
        }
        else
        {
            _memoryTimer.Stop();
        }
    }

    internal void SetMemoryHidden(bool hidden)
    {
        _memoryHidden = hidden;
        UpdateMemoryToggleVisual();
        if (hidden)
        {
            _memoryTimer.Stop();
            RenderMemorySnapshot(null);
        }
        else
        {
            RenderMemorySnapshot(_lastMemorySnapshot);
            if (_attached && _windowVisible)
            {
                _memoryTimer.Start();
                RequestMemoryRefresh();
            }
        }
    }

    private void UpdateMemoryToggleVisual()
    {
        panelMemoryStats.Opacity = _memoryHidden ? 0.42 : 1.0;
        iconToggleMemory.Data = Geometry.Parse(_memoryHidden ? EyeOffIconData : EyeOpenIconData);
        ToolTip.SetTip(btnToggleMemory, Loc.Get(_memoryHidden ? "V2F_MemShowTip" : "V2F_MemHideTip"));
    }

    private void RequestMemoryRefresh()
    {
        if (!_attached || !_windowVisible || _memoryHidden || Interlocked.Exchange(ref _memoryRefreshInFlight, 1) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            ProcessMemorySnapshot? snapshot = null;
            try
            {
                snapshot = CoreManager.Instance.CaptureProcessMemorySnapshot();
            }
            catch
            {
                // Keep UI responsive and retain previous reading on transient OS errors.
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    Interlocked.Exchange(ref _memoryRefreshInFlight, 0);
                    if (_attached && snapshot is not null)
                    {
                        _lastMemorySnapshot = snapshot;
                        if (!_memoryHidden)
                        {
                            RenderMemorySnapshot(snapshot);
                        }
                    }
                });
            }
        });
    }

    private void RenderMemorySnapshot(ProcessMemorySnapshot? snapshot)
    {
        var unitMb = Loc.Get("V2F_UnitMB");
        var unitGb = Loc.Get("V2F_UnitGB");
        var notRunning = Loc.Get("V2F_MemNotRunning");

        if (snapshot is null)
        {
            txtMemTotal.Text = Loc.Format("V2F_MemTotal", "–");
            txtMemUiValue.Text = "–";
            txtMemXrayValue.Text = "–";
            txtMemMihomoValue.Text = "–";
            return;
        }

        ToolTip.SetTip(tileMemUi, snapshot.Ui.ProcessName);
        txtMemUiValue.Text = ProcessMemoryMonitor.FormatMemory(snapshot.Ui.Bytes, unitMb, unitGb);

        ToolTip.SetTip(tileMemXray, snapshot.Xray.ProcessName);
        txtMemXrayValue.Text = snapshot.Xray.Bytes is > 0
            ? ProcessMemoryMonitor.FormatMemory(snapshot.Xray.Bytes, unitMb, unitGb)
            : notRunning;

        ToolTip.SetTip(tileMemMihomo, snapshot.Mihomo.ProcessName);
        txtMemMihomoValue.Text = snapshot.Mihomo.Bytes is > 0
            ? ProcessMemoryMonitor.FormatMemory(snapshot.Mihomo.Bytes, unitMb, unitGb)
            : notRunning;

        var totalText = snapshot.TotalBytes > 0
            ? ProcessMemoryMonitor.FormatMemory(snapshot.TotalBytes, unitMb, unitGb)
            : "–";
        txtMemTotal.Text = Loc.Format("V2F_MemTotal", totalText);
    }

    private void OnGuardStateChanged() => Dispatcher.UIThread.Post(RefreshGuardIndicator);

    private void RefreshGuardIndicator()
    {
        var ruleCount = GuardRegistry.Default.GetSnapshot().Rules.Count;
        txtGuardStatus.Text = Loc.Format("V2F_GuardIndicatorActive", ruleCount);
        var hitCount = GuardHitLog.Default.GetRecent(GuardHitLog.DefaultCapacity).Count;
        badgeGuardHits.IsVisible = hitCount > 0;
        txtGuardHitCount.Text = hitCount.ToString();
        var brushKey = hitCount > 0 ? "V2FluxDangerBrush" : "V2FluxSuccessBrush";
        if (Application.Current is { } app
            && app.TryFindResource(brushKey, app.ActualThemeVariant, out var res)
            && res is Avalonia.Media.IBrush brush)
        {
            iconGuardShield.Foreground = brush;
        }
    }

    private async Task ShowGuardHitLogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var entries = GuardHitLog.Default.GetRecent(50);
        var body = entries.Count == 0
            ? Loc.Get("V2F_GuardHitLogEmpty")
            : string.Join('\n', entries.Select(e =>
                $"- {e.TimestampUtc:HH:mm:ss} [{e.Action}] {e.Target} ({e.Source} / {e.Category})"));
        await new V2FluxDocWindow(Loc.Get("V2F_GuardHitLogTitle"), body).ShowDialog(owner);
    }
}
