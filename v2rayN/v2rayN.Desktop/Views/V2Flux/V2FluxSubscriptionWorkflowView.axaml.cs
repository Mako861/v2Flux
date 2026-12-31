#nullable enable
using DialogHostAvalonia;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxSubscriptionWorkflowView : ReactiveUserControl<SubscriptionWorkflowViewModel>
{
    public V2FluxSubscriptionWorkflowView()
    {
        InitializeComponent();
        btnClose.Click += (_, _) => DialogHost.Close(null);

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Subscriptions, view => view.subscriptionList.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.UseProxy, view => view.chkUseProxy.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoTestAfterUpdateSubscription, view => view.chkAutoTest.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRemoveInvalidAfterTest, view => view.chkAutoRemove.IsChecked).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoSortAfterTest, view => view.chkAutoSort.IsChecked).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.subscriptionOptions.IsEnabled, busy => !busy).DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsBusy, view => view.subscriptionList.IsEnabled, busy => !busy).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.RunCmd, view => view.btnRun).DisposeWith(disposables);

            if (ViewModel is not null)
            {
                V2FluxUiAction.Dispatch(() => ViewModel.LoadSubscriptionsAsync());
            }
        });
    }
}
