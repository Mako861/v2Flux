#nullable enable
using v2rayN.Desktop.Common;
using CliWrap.Buffered;
using DialogHostAvalonia;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxSudoPasswordInputView : UserControl
{
    public V2FluxSudoPasswordInputView()
    {
        InitializeComponent();

        Loaded += (_, _) => txtPassword.Focus();

        btnSave.Click += (_, _) => V2FluxUiAction.Dispatch(() => SavePasswordAsync());
        btnCancel.Click += (_, _) => DialogHost.Close(null);
    }

    private async Task SavePasswordAsync()
    {
        if (txtPassword.Text.IsNullOrEmpty())
        {
            txtPassword.Focus();
            return;
        }

        var password = txtPassword.Text;
        btnSave.IsEnabled = false;

        try
        {
            if (await CheckSudoPasswordAsync(password))
            {
                await Dispatcher.UIThread.InvokeAsync(() => DialogHost.Close(null, password));
            }
            else
            {
                NoticeManager.Instance.Enqueue(ResUI.SudoIncorrectPasswordTip);
                txtPassword.Focus();
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("SudoPassword", ex);
        }
        finally
        {
            btnSave.IsEnabled = true;
        }
    }

    private static async Task<bool> CheckSudoPasswordAsync(string password)
    {
        try
        {
            var arg = new List<string> { "-c", "sudo -S echo SUDO_CHECK" };
            var result = await CliWrap.Cli.Wrap(Global.LinuxBash)
                .WithArguments(arg)
                .WithStandardInputPipe(CliWrap.PipeSource.FromString(password))
                .ExecuteBufferedAsync();

            return result.ExitCode == 0;
        }
        catch (Exception ex)
        {
            Logging.SaveLog("CheckSudoPassword", ex);
            return false;
        }
    }
}
