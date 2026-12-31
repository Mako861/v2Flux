#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxExpiryReminderWindow : Window
{
    private readonly string? _webPageUrl;
    private readonly string? _supportUrl;

    // Avalonia XAML loader requires a public parameterless constructor.
    public V2FluxExpiryReminderWindow() : this(new SubscriptionExpiryNotice("3d", Loc.Get("V2F_S014"), string.Empty, null, null, null))
    {
    }

    public V2FluxExpiryReminderWindow(SubscriptionExpiryNotice notice)
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);

        _webPageUrl = notice.WebPageUrl;
        _supportUrl = notice.SupportUrl;

        Title = notice.Title;
        txtTitle.Text = notice.Title;
        txtMessage.Text = notice.Message;

        if (!string.IsNullOrWhiteSpace(notice.Announce))
        {
            boxAnnounce.IsVisible = true;
            txtAnnounce.Text = notice.Announce;
        }

        if (!string.IsNullOrWhiteSpace(_webPageUrl))
        {
            btnWebPage.IsVisible = true;
            btnWebPage.Click += (_, _) => ProcUtils.ProcessStart(_webPageUrl);
        }

        if (!string.IsNullOrWhiteSpace(_supportUrl))
        {
            btnSupport.IsVisible = true;
            btnSupport.Click += (_, _) => ProcUtils.ProcessStart(_supportUrl);
        }

        btnOk.Click += (_, _) => Close();
    }
}
