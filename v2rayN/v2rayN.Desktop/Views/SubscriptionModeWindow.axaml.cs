using v2rayN.Desktop.Base;
using v2rayN.Desktop.ViewModels;

namespace v2rayN.Desktop.Views;

public partial class SubscriptionModeWindow : WindowBase<SubscriptionModeViewModel>
{
    public SubscriptionModeWindow()
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);
        btnOk.Click += (_, _) => Close(true);
        btnCancel.Click += (_, _) => Close(false);
    }
}
