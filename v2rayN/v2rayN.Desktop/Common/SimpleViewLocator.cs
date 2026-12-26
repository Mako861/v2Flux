using Avalonia.Controls.Templates;
using v2rayN.Desktop.ViewModels;
using v2rayN.Desktop.Views;

namespace v2rayN.Desktop.Common;

public class SimpleViewLocator : IDataTemplate
{
    private static readonly Lazy<SimpleViewLocator> _instance = new(() => new SimpleViewLocator());

    private readonly Dictionary<Type, Func<Control?>> _locator = new();

    private SimpleViewLocator()
    {
        RegisterViewFactory<AddGroupServerViewModel, AddGroupServerWindow>();
        RegisterViewFactory<AddServer2ViewModel, AddServer2Window>();
        RegisterViewFactory<AddServerViewModel, AddServerWindow>();
        RegisterViewFactory<BackupAndRestoreViewModel, BackupAndRestoreView>();
        RegisterViewFactory<CheckUpdateViewModel, CheckUpdateView>();
        RegisterViewFactory<ClashConnectionsViewModel, ClashConnectionsView>();
        RegisterViewFactory<ClashProxiesViewModel, ClashProxiesView>();
        RegisterViewFactory<DNSSettingViewModel, DNSSettingWindow>();
        RegisterViewFactory<FullConfigTemplateViewModel, FullConfigTemplateWindow>();
        RegisterViewFactory<GlobalHotkeySettingViewModel, GlobalHotkeySettingWindow>();
        RegisterViewFactory<MainWindowViewModel, MainWindow>();
        RegisterViewFactory<MsgViewModel, MsgView>();
        RegisterViewFactory<OptionSettingViewModel, OptionSettingWindow>();
        RegisterViewFactory<ProfilesSelectViewModel, ProfilesSelectWindow>();
        RegisterViewFactory<ProfilesViewModel, ProfilesView>();
        RegisterViewFactory<RoutingRuleDetailsViewModel, RoutingRuleDetailsWindow>();
        RegisterViewFactory<RoutingRuleSettingViewModel, RoutingRuleSettingWindow>();
        RegisterViewFactory<RoutingSettingViewModel, RoutingSettingWindow>();
        RegisterViewFactory<StatusBarViewModel, StatusBarView>();
        RegisterViewFactory<SubEditViewModel, SubEditWindow>();
        RegisterViewFactory<SubSettingViewModel, SubSettingWindow>();
        RegisterViewFactory<SubscriptionModeViewModel, SubscriptionModeWindow>();
        RegisterViewFactory<ThemeSettingViewModel, ThemeSettingView>();

        // v2Flux UI overrides (keep upstream Views/* untouched for clean sync/* merges)
        _locator[typeof(AddGroupServerViewModel)] = () => new Views.V2Flux.V2FluxAddGroupServerWindow();
        _locator[typeof(AddServer2ViewModel)] = () => new Views.V2Flux.V2FluxAddServer2Window();
        _locator[typeof(AddServerViewModel)] = () => new Views.V2Flux.V2FluxAddServerWindow();
        _locator[typeof(BackupAndRestoreViewModel)] = () => new Views.V2Flux.V2FluxBackupAndRestoreView();
        _locator[typeof(ClashProxiesViewModel)] = () => new Views.V2Flux.V2FluxClashProxiesView();
        _locator[typeof(DNSSettingViewModel)] = () => new Views.V2Flux.V2FluxDNSSettingWindow();
        _locator[typeof(FullConfigTemplateViewModel)] = () => new Views.V2Flux.V2FluxFullConfigTemplateWindow();
        _locator[typeof(GlobalHotkeySettingViewModel)] = () => new Views.V2Flux.V2FluxGlobalHotkeySettingWindow();
        _locator[typeof(MsgViewModel)] = () => new Views.V2Flux.V2FluxMsgView();
        _locator[typeof(ProfilesSelectViewModel)] = () => new Views.V2Flux.V2FluxProfilesSelectWindow();
        _locator[typeof(RoutingRuleDetailsViewModel)] = () => new Views.V2Flux.V2FluxRoutingRuleDetailsWindow();
        _locator[typeof(RoutingRuleSettingViewModel)] = () => new Views.V2Flux.V2FluxRoutingRuleSettingWindow();
        _locator[typeof(RoutingSettingViewModel)] = () => new Views.V2Flux.V2FluxRoutingSettingWindow();
        _locator[typeof(SubEditViewModel)] = () => new Views.V2Flux.V2FluxSubEditWindow();
        _locator[typeof(SubSettingViewModel)] = () => new Views.V2Flux.V2FluxSubSettingWindow();
    }

    public static SimpleViewLocator Instance => _instance.Value;

    public Control Build(object? data)
    {
        if (data is null)
        {
            return new TextBlock { Text = "No VM provided" };
        }

        _locator.TryGetValue(data.GetType(), out var factory);

        return factory?.Invoke() ?? new TextBlock { Text = $"VM Not Registered: {data.GetType()}" };
    }

    public bool Match(object? data)
    {
        return data is MyReactiveObject;
    }

    public void RegisterViewFactory<TViewModel>(Func<Control> factory) where TViewModel : class
    {
        _locator.Add(typeof(TViewModel), factory);
    }

    public void RegisterViewFactory<TViewModel, TView>()
        where TViewModel : class
        where TView : Control, new()
    {
        _locator.Add(typeof(TViewModel), () => new TView());
    }
}
