#nullable enable
using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxMonitoringView : UserControl
{
    private Control? _logsView;
    private Control? _connectionsView;
    private Control? _proxiesView;
    private ClashConnectionsViewModel? _connectionsVm;
    private NotifyCollectionChangedEventHandler? _connChangedHandler;
    private int _countUpdatePending;
    private bool _attached;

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

        AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            SubscribeConnections();
            UpdateCountImmediate();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            UnsubscribeConnections();
        };
    }

    public void AttachViews(Control logsView, Control connectionsView, Control proxiesView, ClashConnectionsViewModel? connectionsVm)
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
            1 => _connectionsView,
            2 => _proxiesView,
            _ => _logsView
        };

        if (changed)
        {
            ActiveTabChanged?.Invoke(index);
        }
    }
}
