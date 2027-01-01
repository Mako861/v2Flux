#nullable enable
using Avalonia.Controls;
using Avalonia.Threading;
using ServiceLib.ViewModels;

using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxServerListActionsWindow : Window
{
    public V2FluxServerListActionsWindow()
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);
        btnClose.Click += (_, _) => Close();
    }

    public V2FluxServerListActionsWindow(
        MainWindowViewModel mainVm,
        Action? onOpenWorkflow = null,
        Action? onOpenSubSettings = null,
        Action? onTestResultsCleared = null)
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);

        var pvm = mainVm.ProfilesViewModel;

        btnUpdCurDirect.Click += (_, _) => RunAndClose(mainVm.SubGroupUpdateCmd);
        btnUpdCurProxy.Click += (_, _) => RunAndClose(mainVm.SubGroupUpdateViaProxyCmd);
        btnUpdAllDirect.Click += (_, _) => RunAndClose(mainVm.SubUpdateCmd);
        btnUpdAllProxy.Click += (_, _) => RunAndClose(mainVm.SubUpdateViaProxyCmd);
        btnWorkflow.Click += (_, _) => { Close(); onOpenWorkflow?.Invoke(); };

        btnSortPing.Click += (_, _) => RunAndClose(pvm.SortServerResultCmd);
        btnMixedTest.Click += (_, _) => RunAndClose(pvm.MixedTestServerCmd);
        btnClearTestResults.Click += (_, _) =>
        {
            Close();
            Dispatcher.UIThread.Post(() => V2FluxUiAction.Dispatch(async () =>
            {
                await pvm.ClearAllTestResultsAsync();
                onTestResultsCleared?.Invoke();
                NoticeManager.Instance.Enqueue(V2FluxLocalization.Get("V2F_ClearAllTestsDone"));
            }));
        };
        btnRemoveDup.Click += (_, _) => RunAndClose(pvm.RemoveDuplicateServerCmd);
        btnRemoveInvalid.Click += (_, _) => RunAndClose(pvm.RemoveInvalidServerResultCmd);
        btnRemoveInsecure.Click += (_, _) => RunAndClose(pvm.RemoveInsecureServerCmd);
        btnGroupAll.Click += (_, _) => RunAndClose(pvm.GenGroupAllServerCmd);
        btnGroupRegion.Click += (_, _) => RunAndClose(pvm.GenGroupRegionServerCmd);
        btnSubSettings.Click += (_, _) => { Close(); onOpenSubSettings?.Invoke(); };

        btnClose.Click += (_, _) => Close();
    }

    private void RunAndClose(ReactiveCommand<RxVoid, RxVoid>? command)
    {
        Close();
        if (command is not null)
        {
            Dispatcher.UIThread.Post(() => command.ExecuteSafe("ServerListActions"));
        }
    }
}
