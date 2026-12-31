#nullable enable
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using ServiceLib.Manager;
using V2Flux.Core;
using v2rayN.Desktop.Common;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxPickProcessWindow : Window
{
    private readonly Func<UserRule, Task<(bool Added, string Message)>> _onRuleSelectedAsync;
    private IReadOnlyList<RunningProcessEntry> _allProcesses = [];
    private int _reloadVersion;
    private bool _closed;
    private bool _applying;

    public V2FluxPickProcessWindow() : this(null)
    {
    }

    public V2FluxPickProcessWindow(Func<UserRule, Task<(bool Added, string Message)>>? onRuleSelectedAsync)
    {
        _onRuleSelectedAsync = onRuleSelectedAsync ?? (rule => V2FluxProcessRuleActions.SaveAndApplyRuleAsync(rule));
        InitializeComponent();
        V2FluxWindowChrome.Apply(this);

        cmbPolicy.ItemsSource = new[] { "PROXY", "DIRECT", "REJECT" };
        cmbPolicy.SelectedIndex = 0;

        RefreshPlacementChoices();
        cmbPlacement.SelectedIndex = 1; // Default: sync with subscription (end of list)

        txtSearch.TextChanged += (_, _) => ApplyFilter();
        chkHideSystem.IsCheckedChanged += (_, _) => ApplyFilter();
        btnRefresh.Click += (_, _) => V2FluxUiAction.Dispatch(ReloadProcessesAsync);
        btnClose.Click += (_, _) => Close();
        Closed += (_, _) => _closed = true;

        Loc.Watch(this, () =>
        {
            RefreshPlacementChoices();
            ApplyFilter();
        });

        V2FluxUiAction.Dispatch(ReloadProcessesAsync);
    }

    internal void SetProcessesForTest(IReadOnlyList<RunningProcessEntry> entries)
    {
        Interlocked.Increment(ref _reloadVersion);
        _allProcesses = entries;
        ApplyFilter();
    }

    private void RefreshPlacementChoices()
    {
        var selected = cmbPlacement.SelectedIndex >= 0 ? cmbPlacement.SelectedIndex : 1;
        cmbPlacement.ItemsSource = new[]
        {
            Loc.Get("V2F_PlacementTop"),
            Loc.Get("V2F_PlacementBottom")
        };
        cmbPlacement.SelectedIndex = Math.Clamp(selected, 0, 1);
    }

    private UserRulePlacement SelectedPlacement =>
        cmbPlacement.SelectedIndex == 0 ? UserRulePlacement.Top : UserRulePlacement.Bottom;

    private string SelectedPolicy =>
        cmbPolicy.SelectedItem as string ?? "PROXY";

    private async Task ReloadProcessesAsync()
    {
        var version = Interlocked.Increment(ref _reloadVersion);
        btnRefresh.IsEnabled = false;
        try
        {
            var entries = await Task.Run(V2FluxProcessRuleActions.EnumerateRunningProcesses);
            if (_closed || version != _reloadVersion)
            {
                return;
            }
            _allProcesses = entries;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"V2FluxPickProcessWindow.ReloadProcessesAsync: {ex.GetType().Name}");
        }
        finally
        {
            if (!_closed)
            {
                btnRefresh.IsEnabled = true;
            }
        }
    }

    private void ApplyFilter()
    {
        var hideSystem = chkHideSystem.IsChecked == true;
        var query = txtSearch.Text?.Trim() ?? string.Empty;
        IEnumerable<RunningProcessEntry> items = _allProcesses;
        if (hideSystem)
        {
            items = items.Where(p => !V2FluxProcessRuleActions.IsSystemProcessPath(p.ExecutablePath));
        }
        if (!string.IsNullOrEmpty(query))
        {
            items = items.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (p.ExecutablePath?.Contains(query, StringComparison.OrdinalIgnoreCase) == true));
        }
        var filtered = items.ToList();
        lstProcesses.ItemsSource = filtered;
        txtProcessCount.Text = Loc.Format("V2F_ProcessCount", filtered.Count);
    }

    private void AddExactExe_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if ((sender as Button)?.DataContext is not RunningProcessEntry entry)
        {
            return;
        }
        var rule = V2FluxProcessRuleActions.BuildExactExeRule(
            entry.ExecutablePath, entry.Name, SelectedPolicy, SelectedPlacement);
        await EmitRuleAsync(rule);
    });

    private void AddProcessFolder_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if ((sender as Button)?.DataContext is not RunningProcessEntry entry)
        {
            return;
        }
        var rule = V2FluxProcessRuleActions.BuildProcessFolderRule(
            entry.ExecutablePath, SelectedPolicy, SelectedPlacement);
        await EmitRuleAsync(rule);
    });

    private async Task EmitRuleAsync(UserRule? rule)
    {
        if (_applying)
        {
            return;
        }
        if (rule is null)
        {
            SetStatus(Loc.Get("V2F_RuleNoPathNotice"), added: false);
            return;
        }

        _applying = true;
        try
        {
            var (added, message) = await _onRuleSelectedAsync(rule);
            SetStatus(message, added);
            NoticeManager.Instance.SendMessageAndEnqueue(message);
        }
        catch (Exception ex)
        {
            var message = Loc.Format("V2F_SaveException", ex.GetType().Name);
            SetStatus(message, added: false);
            NoticeManager.Instance.SendMessageAndEnqueue(message);
        }
        finally
        {
            _applying = false;
        }
    }

    private void SetStatus(string message, bool added)
    {
        txtStatus.Text = message;
        var brushKey = added ? "V2FluxAccentBrush" : "V2FluxMutedBrush";
        if (this.TryFindResource(brushKey, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            txtStatus.Foreground = brush;
        }
    }
}
