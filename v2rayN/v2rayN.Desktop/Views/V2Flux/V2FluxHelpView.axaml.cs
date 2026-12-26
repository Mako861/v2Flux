using Avalonia.Controls;
using ServiceLib.V2Flux;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxHelpView : UserControl
{
    public event Action? NavigateHomeRequested;
    public event Action? NavigateRulesRequested;
    public event Action<int>? NavigateSettingsRequested;
    public event Action? NavigateUpdatesRequested;
    public event Action? ExportDiagLogRequested;
    public event Action? RunVpnDiagnosticsRequested;

    public V2FluxHelpView()
    {
        InitializeComponent();

        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        txtVersion.Text = Utils.GetDisplayVersion();
        txtAboutMeta.Text = $"Модификация клиента v2RayN {V2FluxConstants.CoreVersion} ({V2FluxConstants.CoreRevision[..8]}, {arch}, GPL-3.0). Схема работы: Mihomo (TUN + правила) → Xray (соединения).";

        // VPN Diagnostics is currently hidden until reworked.
        btnVpnDiag.IsVisible = false;

        btnHelpGoHome.Click += (_, _) => NavigateSettingsRequested?.Invoke(0);
        btnHelpGoSettingsKs.Click += (_, _) => NavigateSettingsRequested?.Invoke(1);
        btnHelpGoRules.Click += (_, _) => NavigateRulesRequested?.Invoke();
        btnHelpGoSettingsSubs.Click += (_, _) => NavigateSettingsRequested?.Invoke(0);
        btnGithubV2Flux.Click += (_, _) => ProcUtils.ProcessStart(V2FluxConstants.RepositoryUrl);
        btnGithubUpstream.Click += (_, _) => ProcUtils.ProcessStart(V2FluxConstants.UpstreamRepositoryUrl);
        btnCheckUpdates.Click += (_, _) => NavigateUpdatesRequested?.Invoke();
        btnDiagLog.Click += (_, _) => ExportDiagLogRequested?.Invoke();
        btnVpnDiag.Click += (_, _) => RunVpnDiagnosticsRequested?.Invoke();

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
        foreach (var it in coreInfo.Where(t => t.CoreType is not ECoreType.v2fly and not ECoreType.hysteria))
        {
            var url = it.Url?.Replace(@"/releases", "");
            if (string.IsNullOrWhiteSpace(url)) continue;
            var label = string.Format(ResUI.menuWebsiteItem, it.CoreType.ToString().Replace("_", " ")).UpperFirstChar();
            var btn = new Button
            {
                Content = label,
                FontSize = 12,
                Padding = new Thickness(10, 5),
                Classes = { "v2f-btn-ghost" }
            };
            btn.Click += (_, _) => ProcUtils.ProcessStart(url);
            coreLinksWrap.Children.Add(btn);
        }
    }
}
