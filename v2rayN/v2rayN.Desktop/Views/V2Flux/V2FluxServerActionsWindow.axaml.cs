#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using Avalonia.Threading;
using ServiceLib.ViewModels;

using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxServerActionsWindow : Window
{
    private readonly ProfileItemModel? _profile;
    private readonly ProfilesViewModel? _vm;

    // Avalonia XAML loader requires a public parameterless constructor.
    public V2FluxServerActionsWindow()
    {
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);
        btnClose.Click += (_, _) => Close();
    }

    public V2FluxServerActionsWindow(ProfileItemModel profile, ProfilesViewModel vm)
    {
        _profile = profile;
        _vm = vm;
        InitializeComponent();
        v2rayN.Desktop.Common.V2FluxWindowChrome.Apply(this);

        var subLabel = string.IsNullOrWhiteSpace(profile.SubRemarks) ? Loc.Get("V2F_S150") : profile.SubRemarks;
        txtKicker.Text = Loc.Format("V2F_ManageProfile", subLabel.ToUpperInvariant());
        txtTitle.Text = profile.Remarks ?? profile.Address ?? Loc.Get("V2F_S150");

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.Address))
        {
            metaParts.Add(profile.Port > 0 ? $"{profile.Address}:{profile.Port}" : profile.Address);
        }
        if (profile.ConfigType != EConfigType.Custom)
        {
            metaParts.Add(profile.ConfigType.ToString());
        }
        txtMeta.Text = string.Join(" · ", metaParts);
        RefreshProfileReadouts();

        btnActivate.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            SelectTarget();
            Close();
            if (_vm is not null && _profile is not null)
            {
                await _vm.SetDefaultServer(_profile.IndexId);
            }
        });

        btnResetData.Click += (_, _) => V2FluxUiAction.Dispatch(async () =>
        {
            if (_vm is null || _profile is null)
            {
                return;
            }
            btnResetData.IsEnabled = false;
            try
            {
                await _vm.ClearProfileStatsAndTestsAsync(_profile.IndexId);
                RefreshProfileReadouts();
                NoticeManager.Instance.Enqueue(Loc.Get("V2F_ResetProfileDataDone"));
            }
            catch (Exception ex)
            {
                Logging.SaveLog("V2FluxServerActionsWindow.ResetData", ex);
                NoticeManager.Instance.Enqueue(ex.Message);
            }
            finally
            {
                btnResetData.IsEnabled = true;
            }
        });

        btnRealPing.Click += (_, _) => RunSpeedtestAndClose(ESpeedActionType.Realping);
        btnTcping.Click += (_, _) => RunSpeedtestAndClose(ESpeedActionType.Tcping);
        btnSpeedtest.Click += (_, _) => RunSpeedtestAndClose(ESpeedActionType.Speedtest);
        btnUdpTest.Click += (_, _) => RunSpeedtestAndClose(ESpeedActionType.UdpTest);
        btnEdit.Click += (_, _) => RunAndClose(_vm?.EditServerCmd);
        btnClone.Click += (_, _) => RunAndClose(_vm?.CopyServerCmd);
        btnShareQr.Click += (_, _) => RunAndClose(_vm?.ShareServerCmd);
        btnCopyUrl.Click += (_, _) => RunAndClose(_vm?.Export2ShareUrlCmd);
        btnExportConfig.Click += (_, _) => RunAndClose(_vm?.Export2ClientConfigCmd);
        btnMoveUp.Click += (_, _) => RunAndClose(_vm?.MoveUpCmd);
        btnMoveDown.Click += (_, _) => RunAndClose(_vm?.MoveDownCmd);
        btnDelete.Click += (_, _) => RunAndClose(_vm?.RemoveServerCmd);
        btnClose.Click += (_, _) => Close();
    }

    private void RefreshProfileReadouts()
    {
        if (_profile is null)
        {
            return;
        }

        var pingText = string.IsNullOrWhiteSpace(_profile.DelayVal)
            ? Loc.Get("V2F_S155")
            : Loc.Format("V2F_CurrentResult", _profile.DelayVal);
        txtPingSub.Text = pingText;
        var speedDisplay = ServerCardRow.FormatSpeedDisplay(_profile.SpeedVal);
        txtSpeedSub.Text = string.IsNullOrWhiteSpace(speedDisplay)
            ? Loc.Get("V2F_S158")
            : Loc.Format("V2F_CurrentSpeed", speedDisplay);
        txtUdpSub.Text = _profile.UdpDelay > 0
            ? Loc.Format("V2F_UdpOkTip", _profile.UdpDelay)
            : _profile.UdpDelay < 0
                ? Loc.Get("V2F_UdpFailTip")
                : Loc.Get("V2F_S160");

        txtTrafficToday.Text = FormatTrafficPair(_profile.TodayDown, _profile.TodayUp);
        txtTrafficTotal.Text = FormatTrafficPair(_profile.TotalDown, _profile.TotalUp);
        txtTrafficDisabledHint.IsVisible = ConfigTextHandler.Config.GuiItem?.EnableStatistics != true;
    }

    private static string FormatTrafficPair(string? down, string? up)
    {
        var hasDown = !string.IsNullOrWhiteSpace(down);
        var hasUp = !string.IsNullOrWhiteSpace(up);
        if (!hasDown && !hasUp)
        {
            return "–";
        }
        return $"↓ {(hasDown ? down : "0 B")} · ↑ {(hasUp ? up : "0 B")}";
    }

    private void SelectTarget()
    {
        if (_vm is null || _profile is null)
        {
            return;
        }
        _vm.SelectedProfile = _profile;
        _vm.SelectedProfiles = [_profile];
    }

    private void RunSpeedtestAndClose(ESpeedActionType actionType)
    {
        SelectTarget();
        Close();
        if (_vm is not null)
        {
            V2FluxUiAction.Dispatch(() => _vm.ServerSpeedtest(actionType));
        }
    }

    private void RunAndClose(ReactiveCommand<RxVoid, RxVoid>? command)
    {
        SelectTarget();
        Close();
        if (command is not null)
        {
            Dispatcher.UIThread.Post(() => command.ExecuteSafe("ServerActions"));
        }
    }
}
