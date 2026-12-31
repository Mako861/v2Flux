#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using ServiceLib.V2Flux;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxHelpView : UserControl
{
    public event Action? NavigateHomeRequested;
    public event Action? NavigateRulesRequested;
    public event Action<int>? NavigateSettingsRequested;
    public event Action? NavigateUpdatesRequested;
    public event Action? ExportDiagLogRequested;

    public V2FluxHelpView()
    {
        InitializeComponent();
        imgHelpLogo.Source = V2FluxWindowChrome.GetBrandIcon(96);

        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
        txtVersion.Text = Utils.GetDisplayVersion();
        void RefreshAbout() => txtAboutMeta.Text = Loc.Format("V2F_About", V2FluxConstants.CoreVersion, V2FluxConstants.CoreRevision[..8], arch);
        RefreshAbout();
        Loc.Watch(this, RefreshAbout);

        btnHelpGoHome.Click += (_, _) => NavigateHomeRequested?.Invoke();
        btnHelpGoSettingsKs.Click += (_, _) => NavigateSettingsRequested?.Invoke(1);
        btnHelpGoRules.Click += (_, _) => NavigateRulesRequested?.Invoke();
        btnHelpGoSettingsSubs.Click += (_, _) => NavigateSettingsRequested?.Invoke(0);
        btnGithubV2Flux.Click += (_, _) => ProcUtils.ProcessStart(V2FluxConstants.RepositoryUrl);
        btnGithubUpstream.Click += (_, _) => ProcUtils.ProcessStart(V2FluxConstants.UpstreamRepositoryUrl);
        btnCheckUpdates.Click += (_, _) => NavigateUpdatesRequested?.Invoke();
        btnDiagLog.Click += (_, _) => ExportDiagLogRequested?.Invoke();

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
        foreach (var it in coreInfo.Where(t => t.CoreType is not ECoreType.v2fly and not ECoreType.hysteria))
        {
            var url = it.Url?.Replace(@"/releases", "");
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }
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
