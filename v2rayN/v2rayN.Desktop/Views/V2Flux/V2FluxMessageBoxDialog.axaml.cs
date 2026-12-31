#nullable enable
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxMessageBoxDialog : Window
{
    public V2FluxMessageBoxDialog()
        : this(string.Empty, string.Empty)
    {
    }

    public V2FluxMessageBoxDialog(string caption, string message, bool showCancel = true)
    {
        InitializeComponent();

        if (Design.IsDesignMode)
        {
            caption = "Design Caption";
            message = "Design Message";
        }

        Title = caption;
        txtCaption.Text = caption;
        txtMessage.Text = message;

        btnYes.Click += (_, _) => Close(ButtonResult.Yes);
        btnNo.Click += (_, _) => Close(ButtonResult.No);
        btnNo.IsVisible = showCancel;

        Opened += (_, _) => btnYes.Focus();
        CanMinimize = false;
    }
}
