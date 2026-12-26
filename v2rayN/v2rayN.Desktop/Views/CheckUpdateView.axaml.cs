using ServiceLib.Models.Dto;

namespace v2rayN.Desktop.Views;

public partial class CheckUpdateView : ReactiveUserControl<CheckUpdateViewModel>
{
    public CheckUpdateView()
    {
        InitializeComponent();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.CheckUpdateModels, v => v.lstCheckUpdates.ItemsSource).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.EnableUpdateViaProxy, v => v.togEnableUpdateViaProxy.IsChecked).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckOnlyCmd, v => v.btnCheckOnly).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckUpdateCmd, v => v.btnCheckUpdate).DisposeWith(disposables);
        });
    }

    private async void BtnCheckSingle_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not Button { Tag: CheckUpdateModel item } btn)
        {
            return;
        }
        btn.IsEnabled = false;
        try
        {
            await ViewModel.CheckSingleItemAsync(item);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CheckUpdateView.BtnCheckSingle", ex);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }
}
