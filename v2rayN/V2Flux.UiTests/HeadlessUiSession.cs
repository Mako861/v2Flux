using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using DialogHostAvalonia;
using ReactiveUI.Avalonia;
using Semi.Avalonia;
using Semi.Avalonia.AvaloniaEdit;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using v2rayN.Desktop.Common;

namespace V2Flux.UiTests;

public sealed class HeadlessTestApp : Application
{
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<HeadlessTestApp>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false
            })
            .UseSkia()
            .UseReactiveUI(_ => { });

    public override void Initialize()
    {
        var baseUri = new Uri("avares://v2Flux/");
        Resources.MergedDictionaries.Add(new ResourceInclude(baseUri)
        {
            Source = new Uri("avares://v2Flux/Assets/GlobalResources.axaml")
        });

        Styles.Add(new SemiTheme());
        Styles.Add(new AvaloniaEditSemiTheme());
        Styles.Add(new StyleInclude(baseUri)
        {
            Source = new Uri("avares://Semi.Avalonia.DataGrid/Index.axaml")
        });
        Styles.Add(new DialogHostStyles());
        Styles.Add(new StyleInclude(baseUri)
        {
            Source = new Uri("avares://v2Flux/Assets/GlobalStyles.axaml")
        });
        Styles.Add(new StyleInclude(baseUri)
        {
            Source = new Uri("avares://v2Flux/Assets/V2FluxStyles.axaml")
        });

        HeadlessUiSession.SeedInMemoryConfig();
        V2FluxLocalization.Apply(ConfigTextHandler.Config.UiItem.CurrentLanguage);
        V2FluxTheme.Apply(ConfigTextHandler.Config.UiItem.CurrentTheme);
        V2FluxGridUtils.InstallNonOverlappingScrollBars();
    }
}

public static class HeadlessUiSession
{
    private static readonly Lock Gate = new();
    private static HeadlessUnitTestSession? _session;

    private static HeadlessUnitTestSession EnsureSession()
    {
        lock (Gate)
        {
            _session ??= HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));
            return _session;
        }
    }

    internal static void SeedInMemoryConfig()
    {
        var cfg = new Config
        {
            UiItem = new UIItem { CurrentLanguage = "ru" },
            GuiItem = new GUIItem(),
            CoreBasicItem = new CoreBasicItem(),
            TunModeItem = new TunModeItem(),
            SpeedTestItem = new SpeedTestItem(),
            RoutingBasicItem = new RoutingBasicItem(),
            Mux4RayItem = new Mux4RayItem(),
            SystemProxyItem = new SystemProxyItem(),
            ClashUIItem = new ClashUIItem(),
            CheckUpdateItem = new CheckUpdateItem(),
            HysteriaItem = new HysteriaItem(),
            V2FluxItem = new V2FluxItem(),
            Inbound = [new InItem { LocalPort = 10808, Protocol = "socks" }],
            CoreTypeItem = []
        };
        ConfigState.Instance.SetCurrent(cfg);
    }

    public static Task RunAsync(Action action)
        => EnsureSession().Dispatch(() =>
        {
            action();
            return Task.CompletedTask;
        }, CancellationToken.None);

    public static Task RunAsync(Func<Task> action)
        => RunAsync(() =>
        {
            // Dispatch<T> completes when the delegate returns. Keep pumping UI
            // continuations until the inner task finishes, then propagate its result.
            var task = action();
            if (!task.IsCompleted)
            {
                var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
                var frame = new Avalonia.Threading.DispatcherFrame();
                task.ConfigureAwait(false).GetAwaiter().OnCompleted(() =>
                    dispatcher.Post(() => frame.Continue = false));
                dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
        });
}
