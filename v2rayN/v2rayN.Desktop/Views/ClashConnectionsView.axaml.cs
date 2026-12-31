using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using ServiceLib.V2Flux;
using V2Flux.Core;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views;

public partial class ClashConnectionsView : ReactiveUserControl<ClashConnectionsViewModel>
{
    private static Config _config;
    private static readonly string _tag = "ClashConnectionsView";
    private bool _killingProcess;
    private bool _addingRule;
    private TopLevel? _hookedTopLevel;

    public ClashConnectionsView()
    {
        InitializeComponent();

        _config = ConfigTextHandler.Config;

        btnAutofitColumnWidth.Click += BtnAutofitColumnWidth_Click;
        btnCopySelectedRule.Click += CopyRule_Click;
        menuCopyRule.Click += CopyRule_Click;
        btnKillProcess.Click += KillProcess_Click;
        menuKillProcess.Click += KillProcess_Click;
        btnConnAddExactExe.Click += AddExactExeRule_Click;
        btnConnAddProcessFolder.Click += AddProcessFolderRule_Click;
        btnCloseDetails.Click += (_, _) => ClearSelection();
        btnTabActiveConns.Click += (_, _) => { if (ViewModel is not null) ViewModel.ShowClosed = false; };
        btnTabClosedConns.Click += (_, _) => { if (ViewModel is not null) ViewModel.ShowClosed = true; };
        lstConnections.SelectionChanged += (_, _) => ClearQuickRuleStatus();
        KeyDown += ClashConnectionsView_KeyDown;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;

        cmbConnRulePolicy.ItemsSource = new[] { "PROXY", "DIRECT", "REJECT" };
        cmbConnRulePolicy.SelectedIndex = 0;
        RefreshQuickRulePlacementChoices();
        cmbConnRulePlacement.SelectedIndex = 1;
        Loc.Watch(this, () =>
        {
            RefreshQuickRulePlacementChoices();
            UpdateConnectionTabLabels();
        });

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.ConnectionItems, v => v.lstConnections.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSource, v => v.lstConnections.SelectedItem).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.ConnectionCloseCmd, v => v.menuConnectionClose).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConnectionCloseAllCmd, v => v.menuConnectionCloseAll).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConnectionCloseProcessCmd, v => v.menuConnectionCloseProcess).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConnectionCloseProcessCmd, v => v.btnCloseProcessConnections).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearClosedCmd, v => v.btnClearClosedConns).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.HostFilter, v => v.txtHostFilter.Text).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConnectionCloseAllCmd, v => v.btnConnectionCloseAll).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRefresh, v => v.togAutoRefresh.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.StableOrder, v => v.togStableOrder.IsChecked).DisposeWith(disposables);

            if (ViewModel is not null)
            {
                ViewModel.WhenAnyValue(x => x.ShowClosed, x => x.ActiveCount, x => x.ClosedCount)
                    .ObserveOn(RxSchedulers.MainThreadScheduler)
                    .Subscribe(_ => UpdateConnectionTabLabels())
                    .DisposeWith(disposables);
            }
            UpdateConnectionTabLabels();

            AppEvents.AppExitRequested
              .AsObservable()
              .ObserveOn(RxSchedulers.MainThreadScheduler)
              .Subscribe(_ => StorageUI())
              .DisposeWith(disposables);
        });

        RestoreUI();
    }

    private void UpdateConnectionTabLabels()
    {
        var showClosed = ViewModel?.ShowClosed == true;
        var activeCount = ViewModel?.ActiveCount ?? 0;
        var closedCount = ViewModel?.ClosedCount ?? 0;
        btnTabActiveConns.Content = Loc.Format("V2F_ConnsActiveTab", activeCount);
        btnTabClosedConns.Content = Loc.Format("V2F_ConnsClosedTab", closedCount);
        btnTabActiveConns.Classes.Set("active", !showClosed);
        btnTabClosedConns.Classes.Set("active", showClosed);
        btnClearClosedConns.IsVisible = showClosed;
    }

    private void BtnAutofitColumnWidth_Click(object? sender, RoutedEventArgs e)
    {
        AutofitColumnWidth();
    }

    private void AutofitColumnWidth()
        => V2FluxGridUtils.AutofitColumns(lstConnections);

    private void CopyRule_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var rule = ViewModel?.SelectedSource?.Rule;
        if (string.IsNullOrWhiteSpace(rule))
        {
            return;
        }
        await AvaUtils.SetClipboardData(this, rule);
    });

    private void KillProcess_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (_killingProcess || ViewModel?.SelectedSource is not { } selected)
        {
            return;
        }
        var rawProcess = !string.IsNullOrWhiteSpace(selected.Process) ? selected.Process : selected.ProcessPath;
        var name = V2FluxProcessKiller.NormalizeProcessName(rawProcess);
        if (string.IsNullOrEmpty(name))
        {
            NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_NoProcess"));
            return;
        }
        if (V2FluxProcessKiller.IsProtectedProcessName(name))
        {
            NoticeManager.Instance.SendMessageEx(Loc.Format("V2F_ProtectedProcess", name));
            return;
        }

        _killingProcess = true;
        try
        {
            var confirm = await UI.ShowYesNo(
                Loc.Format("V2F_ConfirmStop", name));
            if (confirm != ButtonResult.Yes)
            {
                return;
            }
            var result = V2FluxProcessKiller.TryKillByName(name);
            NoticeManager.Instance.SendMessageEx(result.Message);
            if (result.Success)
            {
                ViewModel.ConnectionCloseProcessCmd.ExecuteSafe("ClashConnections.CloseProcess");
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}.KillProcess", ex);
            NoticeManager.Instance.SendMessageEx(Loc.Format("V2F_StopFailed", name));
        }
        finally
        {
            _killingProcess = false;
        }
    });

    private void btnClose_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ClashConnectionClose(false);
    }

    private void ClearSelection()
    {
        lstConnections.SelectedItem = null;
        if (ViewModel is not null)
        {
            ViewModel.SelectedSource = null;
        }
    }

    private void RefreshQuickRulePlacementChoices()
    {
        var selected = cmbConnRulePlacement.SelectedIndex >= 0 ? cmbConnRulePlacement.SelectedIndex : 1;
        cmbConnRulePlacement.ItemsSource = new[]
        {
            Loc.Get("V2F_PlacementTop"),
            Loc.Get("V2F_PlacementBottom")
        };
        cmbConnRulePlacement.SelectedIndex = Math.Clamp(selected, 0, 1);
    }

    private UserRulePlacement SelectedQuickRulePlacement =>
        cmbConnRulePlacement.SelectedIndex == 0 ? UserRulePlacement.Top : UserRulePlacement.Bottom;

    private string SelectedQuickRulePolicy =>
        cmbConnRulePolicy.SelectedItem as string ?? "PROXY";

    private void AddExactExeRule_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (ViewModel?.SelectedSource is not { } selected)
        {
            return;
        }
        var rule = V2FluxProcessRuleActions.BuildExactExeRule(
            selected.ProcessPath, selected.Process, SelectedQuickRulePolicy, SelectedQuickRulePlacement);
        await ApplyQuickRuleAsync(rule);
    });

    private void AddProcessFolderRule_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (ViewModel?.SelectedSource is not { } selected)
        {
            return;
        }
        var rule = V2FluxProcessRuleActions.BuildProcessFolderRule(
            selected.ProcessPath, SelectedQuickRulePolicy, SelectedQuickRulePlacement);
        await ApplyQuickRuleAsync(rule);
    });

    private void ClearQuickRuleStatus()
    {
        brdConnRuleStatus.IsVisible = false;
        txtConnRuleStatus.Text = string.Empty;
    }

    private void ShowQuickRuleStatus(string message, bool added)
    {
        txtConnRuleStatus.Text = message;
        var brushKey = added ? "V2FluxAccentBrush" : "V2FluxMutedBrush";
        if (this.TryFindResource(brushKey, ActualThemeVariant, out var value) && value is IBrush brush)
        {
            txtConnRuleStatus.Foreground = brush;
        }
        brdConnRuleStatus.IsVisible = true;
    }

    private async Task ApplyQuickRuleAsync(UserRule? rule)
    {
        if (_addingRule)
        {
            return;
        }
        if (rule is null)
        {
            var noPath = Loc.Get("V2F_RuleNoPathNotice");
            ShowQuickRuleStatus(noPath, added: false);
            NoticeManager.Instance.SendMessageAndEnqueue(noPath);
            return;
        }

        _addingRule = true;
        btnConnAddExactExe.IsEnabled = false;
        btnConnAddProcessFolder.IsEnabled = false;
        try
        {
            var (added, message) = await V2FluxProcessRuleActions.SaveAndApplyRuleAsync(rule);
            ShowQuickRuleStatus(message, added);
            NoticeManager.Instance.SendMessageAndEnqueue(message);
        }
        catch (Exception ex)
        {
            var message = Loc.Format("V2F_SaveException", ex.GetType().Name);
            ShowQuickRuleStatus(message, added: false);
            NoticeManager.Instance.SendMessageAndEnqueue(message);
        }
        finally
        {
            _addingRule = false;
            btnConnAddExactExe.IsEnabled = true;
            btnConnAddProcessFolder.IsEnabled = true;
        }
    }

    private void ClashConnectionsView_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel?.SelectedSource is not null)
        {
            ClearSelection();
            e.Handled = true;
        }
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null || ReferenceEquals(_hookedTopLevel, topLevel))
        {
            return;
        }
        DetachTopLevelHook();
        _hookedTopLevel = topLevel;
        _hookedTopLevel.AddHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed, RoutingStrategies.Tunnel);
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        => DetachTopLevelHook();

    private void DetachTopLevelHook()
    {
        if (_hookedTopLevel is not null)
        {
            _hookedTopLevel.RemoveHandler(InputElement.PointerPressedEvent, OnTopLevelPointerPressed);
            _hookedTopLevel = null;
        }
    }

    private void OnTopLevelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsVisible || ViewModel?.SelectedSource is null
            || cmbConnRulePlacement.IsDropDownOpen || cmbConnRulePolicy.IsDropDownOpen)
        {
            return;
        }

        var insideDetails = false;
        var insideGrid = false;
        var insideInteractiveGridPart = false;
        for (var visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (ReferenceEquals(visual, panelConnectionDetails))
            {
                insideDetails = true;
                break;
            }
            if (visual is DataGridRow or DataGridColumnHeader or ScrollBar)
            {
                insideInteractiveGridPart = true;
            }
            if (ReferenceEquals(visual, lstConnections))
            {
                insideGrid = true;
                break;
            }
        }

        if (insideDetails || (insideGrid && insideInteractiveGridPart))
        {
            return;
        }

        ClearSelection();
    }

    #region UI

    private void RestoreUI()
    {
        try
        {
            var lvColumnItem = _config.ClashUIItem?.ConnectionsColumnItem?.OrderBy(t => t.Index).ToList();
            if (lvColumnItem == null)
            {
                return;
            }

            var displayIndex = 0;
            foreach (var item in lvColumnItem)
            {
                foreach (var item2 in lstConnections.Columns)
                {
                    if (item2.Tag == null)
                    {
                        continue;
                    }
                    if (item2.Tag.Equals(item.Name))
                    {
                        if (item.Width < 0)
                        {
                            item2.IsVisible = false;
                        }
                        else
                        {
                            // Old configs may store a narrow Rule column from a
                            // previous version; never restore it below the minimum
                            // that still shows the ellipsis + tooltip and keeps the
                            // detail strip readable.
                            var width = item.Name == "Rule" ? Math.Max(item.Width, 320) : item.Width;
                            item2.Width = new DataGridLength(width, DataGridLengthUnitType.Pixel);
                            item2.DisplayIndex = displayIndex++;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    private void StorageUI()
    {
        try
        {
            List<ColumnItem> lvColumnItem = [];
            foreach (var item2 in lstConnections.Columns)
            {
                if (item2.Tag == null)
                {
                    continue;
                }
                lvColumnItem.Add(new()
                {
                    Name = (string)item2.Tag,
                    Width = (int)(item2.IsVisible == true ? item2.ActualWidth : -1),
                    Index = item2.DisplayIndex
                });
            }
            _config.ClashUIItem.ConnectionsColumnItem = lvColumnItem;
        }
        catch (Exception ex)
        {
            Logging.SaveLog(_tag, ex);
        }
    }

    #endregion UI
}
