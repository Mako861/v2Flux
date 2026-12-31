using Avalonia.Platform.Storage;
using ServiceLib.Models.Dto;
using v2rayN.Desktop.Common;
using v2rayN.Desktop.Views.V2Flux;
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;

namespace v2rayN.Desktop.Views;

public partial class CheckUpdateView : ReactiveUserControl<CheckUpdateViewModel>
{
    public CheckUpdateView()
    {
        InitializeComponent();
        btnUpdateFromArchive.Click += BtnUpdateFromArchive_Click;
        btnCheckUpdate.Click += BtnCheckUpdate_Click;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.CheckUpdateModels, v => v.lstCheckUpdates.ItemsSource).DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.EnableUpdateViaProxy, v => v.togEnableUpdateViaProxy.IsChecked).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.CheckOnlyCmd, v => v.btnCheckOnly).DisposeWith(disposables);
        });
    }

    private void BtnCheckUpdate_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (ViewModel is null)
        {
            return;
        }

        btnCheckUpdate.IsEnabled = false;
        try
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var confirmed = await V2FluxConfirmWindow.ShowAsync(
                owner,
                Loc.Get("V2F_UpdateLeakWarningTitle"),
                Loc.Get("V2F_UpdateLeakWarningBody"),
                Loc.Get("V2F_UpdateCancel"),
                Loc.Get("V2F_UpdateContinue"));
            if (!confirmed)
            {
                return;
            }

            await ViewModel.CheckUpdateCmd.Execute().ToTask();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CheckUpdateView.BtnCheckUpdate", ex);
            NoticeManager.Instance.SendMessageEx(ex.Message);
        }
        finally
        {
            btnCheckUpdate.IsEnabled = true;
        }
    });

    private void BtnUpdateFromArchive_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        if (ViewModel is null)
        {
            return;
        }
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        btnUpdateFromArchive.IsEnabled = false;
        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.Get("V2F_PickArchiveTitle"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("ZIP archive")
                    {
                        Patterns = ["*.zip"]
                    }
                ]
            });
            var selectedPath = files.Count > 0 ? files[0].TryGetLocalPath() : null;
            if (string.IsNullOrWhiteSpace(selectedPath))
            {
                return;
            }

            var confirm = await UI.ShowYesNo(Loc.Format("V2F_ConfirmLocalUpdate", Path.GetFileName(selectedPath)));
            if (confirm != ButtonResult.Yes)
            {
                return;
            }

            await ViewModel.UpdateFromLocalArchiveAsync(selectedPath);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CheckUpdateView.BtnUpdateFromArchive", ex);
            NoticeManager.Instance.SendMessageEx(ex.Message);
        }
        finally
        {
            btnUpdateFromArchive.IsEnabled = true;
        }
    });

    private void BtnCheckSingle_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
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
    });
}
