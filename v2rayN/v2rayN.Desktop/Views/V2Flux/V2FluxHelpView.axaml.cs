#nullable enable
using Loc = v2rayN.Desktop.Common.V2FluxLocalization;
using Avalonia.Controls;
using ServiceLib.V2Flux;
using V2Flux.Guard;
using v2rayN.Desktop.Common;

namespace v2rayN.Desktop.Views.V2Flux;

public partial class V2FluxHelpView : UserControl
{
    private readonly ServiceMenuUnlockTracker _serviceMenuTracker = new();

    public event Action? NavigateHomeRequested;
    public event Action? NavigateRulesRequested;
    public event Action<int>? NavigateSettingsRequested;
    public event Action? NavigateUpdatesRequested;
    public event Action? ExportDiagLogRequested;

    public V2FluxHelpView()
    {
        InitializeComponent();
        imgHelpLogo.Source = V2FluxWindowChrome.GetBrandIcon(96);
        imgHelpLogo.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(imgHelpLogo).Properties.IsLeftButtonPressed)
            {
                return;
            }
            if (_serviceMenuTracker.RegisterClick() && TopLevel.GetTopLevel(this) is Window owner)
            {
                V2FluxUiAction.Dispatch(() => new V2FluxServiceSettingsWindow().ShowDialog(owner));
            }
        };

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
        btnCheckUpdates.Click += (_, _) => NavigateUpdatesRequested?.Invoke();
        btnDiagLog.Click += (_, _) => ExportDiagLogRequested?.Invoke();

        var coreInfo = CoreInfoManager.Instance.GetCoreInfo();
        foreach (var it in coreInfo.Where(t => t.CoreType is not ECoreType.v2fly and not ECoreType.hysteria))
        {
            var url = ResolveCoreWebsiteUrl(it);
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }
            var label = string.Format(ResUI.menuWebsiteItem, it.CoreType.ToString().Replace("_", " ")).UpperFirstChar();
            var btn = new Button
            {
                Content = label,
                Tag = url,
                FontSize = 12,
                Padding = new Thickness(10, 5),
                Classes = { "v2f-btn-ghost" }
            };
            btn.Click += (_, _) => ProcUtils.ProcessStart(url);
            coreLinksWrap.Children.Add(btn);
        }
    }

    internal static string? ResolveCoreWebsiteUrl(CoreInfo info)
        => info.CoreType == ECoreType.v2rayN
            ? V2FluxConstants.UpstreamRepositoryUrl
            : info.Url?.Replace(@"/releases", "");
}
