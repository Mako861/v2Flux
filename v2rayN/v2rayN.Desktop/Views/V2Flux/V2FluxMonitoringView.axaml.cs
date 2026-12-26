using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Threading;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxMonitoringView : UserControl
{
    private Control? _logsView;
    private Control? _connectionsView;
    private Control? _proxiesView;

    public event Action? ExportDiagLogRequested;

    public V2FluxMonitoringView()
    {
        InitializeComponent();

        btnTabLogs.Click += (_, _) => SelectTab(0);
        btnTabConnections.Click += (_, _) => SelectTab(1);
        btnTabProxies.Click += (_, _) => SelectTab(2);
        btnExportDiag.Click += (_, _) => ExportDiagLogRequested?.Invoke();
    }

    public void AttachViews(Control logsView, Control connectionsView, Control proxiesView, ClashConnectionsViewModel? connectionsVm)
    {
        _logsView = logsView;
        _connectionsView = connectionsView;
        _proxiesView = proxiesView;

        if (connectionsVm is not null)
        {
            void UpdateCount() => txtConnCount.Text = connectionsVm.ConnectionItems.Count.ToString();
            UpdateCount();
            connectionsVm.ConnectionItems.CollectionChanged += (_, _) => Dispatcher.UIThread.Post(UpdateCount);
        }

        SelectTab(0);
    }

    public void SelectTab(int index)
    {
        btnTabLogs.Classes.Set("active", index == 0);
        btnTabConnections.Classes.Set("active", index == 1);
        btnTabProxies.Classes.Set("active", index == 2);

        monitoringHost.Content = index switch
        {
            1 => _connectionsView,
            2 => _proxiesView,
            _ => _logsView
        };
    }
}
