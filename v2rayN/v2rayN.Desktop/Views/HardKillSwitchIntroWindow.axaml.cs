using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using ServiceLib;
using ServiceLib.Handler.Data;
using ServiceLib.Manager;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Views;

public partial class HardKillSwitchIntroWindow : Window
{
    private bool _saving;

    public HardKillSwitchIntroWindow()
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);
        btnContinue.Click += async (_, _) => await SaveAsync(chkEnableHard.IsChecked == true);
        btnLater.Click += async (_, _) => await SaveAsync(false);
        btnKillSwitchHelp.Click += async (_, _) =>
            await new V2FluxDocWindow(Common.V2FluxDocs.KillSwitchTitle, Common.V2FluxDocs.KillSwitchBody).ShowDialog(this);
    }

    private async Task SaveAsync(bool enable)
    {
        if (_saving)
        {
            return;
        }
        _saving = true;
        btnContinue.IsEnabled = false;
        btnLater.IsEnabled = false;
        try
        {
            var config = ConfigTextHandler.Config;
            config.V2FluxItem ??= new();
            config.V2FluxItem.KillSwitchHard = null;
            config.V2FluxItem.KillSwitchEnabled = enable;
            config.V2FluxItem.HardKillSwitchIntroShown = true;
            await ConfigTextHandler.SaveConfig();
            if (!enable && V2FluxHost.Guard.IsHardKillSwitchArmed)
            {
                await V2FluxHost.Guard.DisarmHardKillSwitchAsync();
            }
        }
        catch (Exception ex)
        {
            NoticeManager.Instance.SendMessageEx(Loc.Format("V2F_KillSaveFailed", ex.GetType().Name));
        }
        finally
        {
            _saving = false;
            Close();
        }
    }
}
