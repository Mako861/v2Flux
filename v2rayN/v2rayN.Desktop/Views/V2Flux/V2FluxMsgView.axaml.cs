#nullable enable
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxMsgView : ReactiveUserControl<MsgViewModel>
{
    public V2FluxMsgView()
    {
        InitializeComponent();
        txtMsg.TextArea.TextView.Options.EnableHyperlinks = false;

        this.WhenActivated(disposables =>
        {
            if (ViewModel is null) return;
            this.Bind(ViewModel, vm => vm.MsgFilter, v => v.cmbMsgFilter.Text).DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.AutoRefresh, v => v.togAutoRefresh.IsChecked).DisposeWith(disposables);

            ViewModel.ShowMsgInteraction.RegisterHandler(interaction =>
            {
                var msg = interaction.Input;
                ShowMsg(msg);
                interaction.SetOutput(RxVoid.Default);
            }).DisposeWith(disposables);
        });

        TextEditorKeywordHighlighter.Attach(txtMsg, Global.LogLevelColors.ToDictionary(
            kv => kv.Key,
            kv => (IBrush)new SolidColorBrush(Color.Parse(kv.Value))));
    }

    private void ShowMsg(object msg)
    {
        if (txtMsg.LineCount > ViewModel?.NumMaxMsg)
        {
            ClearMsg();
        }

        txtMsg.AppendText(msg.ToString());
        if (togScrollToEnd.IsChecked ?? true)
        {
            txtMsg.ScrollToEnd();
            Dispatcher.UIThread.Post(() =>
            {
                if (togScrollToEnd.IsChecked ?? true)
                {
                    txtMsg.ScrollTo(txtMsg.LineCount, 0, AvaloniaEdit.Rendering.VisualYPosition.TextBottom, txtMsg.Bounds.Height, 0);
                }
            }, DispatcherPriority.Background);
        }
    }

    public void ClearMsg()
    {
        txtMsg.Clear();
        txtMsg.AppendText("----- Message cleared -----\n");
    }

    private void menuMsgViewSelectAll_Click(object? sender, RoutedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            txtMsg.TextArea.Focus();
            txtMsg.SelectAll();
        }, DispatcherPriority.Render);
    }

    private void menuMsgViewCopy_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var data = txtMsg.SelectedText.TrimEx();
        await AvaUtils.SetClipboardData(this, data);
    });

    private void menuMsgViewCopyAll_Click(object? sender, RoutedEventArgs e) => V2FluxUiAction.Dispatch(async () =>
    {
        var data = txtMsg.Text.TrimEx();
        await AvaUtils.SetClipboardData(this, data);
    });

    private void menuMsgViewClear_Click(object? sender, RoutedEventArgs e)
    {
        ClearMsg();
    }
}
