#nullable enable
using DialogHostAvalonia;
using v2rayN.Desktop.Base;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxSubSettingWindow : WindowBase<SubSettingViewModel>
{
    private bool _manualClose;
    private bool _isDndRegistered;

    public V2FluxSubSettingWindow()
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);

        menuClose.Click += MenuClose_Click;
        btnAutofitColumnWidth.Click += (_, _) => V2FluxGridUtils.AutofitColumns(lstSubscription);
        Loaded += Window_Loaded;
        Closing += Window_Closing;
        KeyDown += Window_KeyDown;
        lstSubscription.DoubleTapped += LstSubscription_DoubleTapped;
        lstSubscription.SelectionChanged += LstSubscription_SelectionChanged;

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null) return;
            this.OneWayBind(ViewModel, vm => vm.SubItems, v => v.lstSubscription.ItemsSource).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedSource, v => v.lstSubscription.SelectedItem).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SubAddCmd, v => v.menuSubAdd).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubDeleteCmd, v => v.menuSubDelete).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubEditCmd, v => v.menuSubEdit).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubShareCmd, v => v.menuSubShare).DisposeWith(disposables);

            this.BindCommand(ViewModel, vm => vm.SubAddCmd, v => v.menuSubAdd2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubDeleteCmd, v => v.menuSubDelete2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubEditCmd, v => v.menuSubEdit2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SubShareCmd, v => v.menuSubShare2).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveTopCmd, v => v.menuMoveTop).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveUpCmd, v => v.menuMoveUp).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveDownCmd, v => v.menuMoveDown).DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.MoveBottomCmd, v => v.menuMoveBottom).DisposeWith(disposables);

            if (ConfigTextHandler.Config.UiItem.EnableDragDropSort && !_isDndRegistered)
            {
                DataGridDragSort.Attach(lstSubscription, new SubItemRowDropHandler(ViewModel));
                _isDndRegistered = true;
            }

            ViewModel.ShowYesNoInteraction.RegisterHandler(async interaction =>
            {
                var result = await UI.ShowYesNo(interaction.Input);
                interaction.SetOutput(result == ButtonResult.Yes);
            }).DisposeWith(disposables);

            ViewModel.ShareSubInteraction.RegisterHandler(async interaction =>
            {
                if (!interaction.Input.IsNullOrEmpty())
                {
                    await DialogHost.Show(new V2FluxQrcodeView(interaction.Input), "dialogHostSub");
                }
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });
    }

    private void LstSubscription_DoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
        => ViewModel?.EditSubAsync(false);

    private void LstSubscription_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ViewModel != null)
        {
            ViewModel.SelectedSources = lstSubscription.SelectedItems.Cast<SubItem>().ToList();
        }
    }

    private void MenuClose_Click(object? sender, RoutedEventArgs e)
    {
        _manualClose = true;
        Close(ViewModel?.IsModified);
    }

    private void Window_Closing(object? sender, WindowClosingEventArgs e)
    {
        if (ViewModel?.IsModified == true && !_manualClose)
        {
            MenuClose_Click(null, new RoutedEventArgs());
        }
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            MenuClose_Click(null, new RoutedEventArgs());
        }
    }

    private void Window_Loaded(object? sender, RoutedEventArgs e)
        => lstSubscription.Focus();

    private sealed class SubItemRowDropHandler(SubSettingViewModel viewModel) : IDataGridRowDropHandler
    {
        private readonly DataGridRowReorderHandler _reorderHandler = new();

        public bool Validate(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);
            return _reorderHandler.Validate(args);
        }

        public bool Execute(DataGridRowDropEventArgs args)
        {
            ArgumentNullException.ThrowIfNull(args);
            if (!_reorderHandler.Execute(args))
            {
                return false;
            }
            V2FluxUiAction.Dispatch(() => viewModel.SaveSortAsync());
            return true;
        }
    }
}
