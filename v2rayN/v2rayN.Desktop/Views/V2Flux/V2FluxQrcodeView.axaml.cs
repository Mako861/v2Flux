#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using DialogHostAvalonia;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxQrcodeView : UserControl
{
    public V2FluxQrcodeView()
    {
        InitializeComponent();
        WireButtons();

        if (Design.IsDesignMode)
        {
            const string url = Global.SystemProxyExceptionsWindows;
            txtContent.Text = url;
            imgQrcode.Source = GetQRCode(url);
        }
    }

    public V2FluxQrcodeView(string? url)
    {
        InitializeComponent();
        WireButtons();

        txtContent.Text = url;
        imgQrcode.Source = GetQRCode(url);

        txtContent.GotFocus += (_, _) => Dispatcher.UIThread.Post(() => txtContent.SelectAll());
    }

    private void WireButtons()
    {
        btnCopy.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (!string.IsNullOrEmpty(txtContent.Text))
            {
                await AvaUtils.SetClipboardData(this, txtContent.Text);
                NoticeManager.Instance.SendMessageEx(Loc.Get("V2F_LinkCopied"));
            }
        });
        btnClose.Click += (_, _) => DialogHost.Close(null);
    }

    private static Bitmap? GetQRCode(string? url)
    {
        try
        {
            var bytes = QRCodeUtils.GenQRCode(url);
            return ByteToBitmap(bytes);
        }
        catch (Exception ex)
        {
            Logging.SaveLog("GetQRCode", ex);
            return null;
        }
    }

    private static Bitmap? ByteToBitmap(byte[]? bytes)
    {
        if (bytes is null)
        {
            return null;
        }

        using var ms = new MemoryStream(bytes);
        return new Bitmap(ms);
    }
}
