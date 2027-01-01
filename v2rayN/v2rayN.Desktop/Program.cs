using v2rayN.Desktop.Common;
using v2rayN.Desktop.Manager;

namespace v2rayN.Desktop;

internal class Program
{
    public static EventWaitHandle ProgramStarted;
    private static Mutex? _instanceMutex;

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            if (ServiceLib.V2Flux.Security.KeyBrokerServiceHost.IsBrokerInvocation(args))
            {
                var exitCode = ServiceLib.V2Flux.Security.KeyBrokerServiceHost.RunAsync().GetAwaiter().GetResult();
                Environment.Exit(exitCode);
                return;
            }

            if (OnStartup(args) == false)
            {
                Environment.Exit(0);
                return;
            }

            BuildAvaloniaApp()
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            // Last line of defense: an unhandled exception raised before the dispatcher
            // unhandled-exception handler is active aborts the process without any trace
            // in the app log (observed on macOS when relaunching right after wake).
            try
            {
                Logging.SaveLog("Unhandled exception during startup or shutdown", ex);
            }
            catch
            {
                // Ignore logging failures
            }
        }
    }

    private static bool OnStartup(string[]? Args)
    {
        if (Utils.IsWindows())
        {
            var exePathKey = Utils.GetMd5(Utils.GetExePath());
            var rebootas = (Args ?? []).Any(t => t == Global.RebootAs);
            ProgramStarted = new EventWaitHandle(false, EventResetMode.AutoReset, exePathKey, out var bCreatedNew);
            if (!rebootas && !bCreatedNew)
            {
                ProgramStarted.Set();
                return false;
            }
        }
        else
        {
            // Keep the named mutex alive for the process lifetime. Discarding the handle lets
            // the runtime finalize it, so the next launch sees no running instance.
            _instanceMutex = new Mutex(true, "v2rayN", out var bOnlyOneInstance);
            if (!bOnlyOneInstance)
            {
                return false;
            }
        }

        if (!ServiceLib.V2Flux.Security.FileAclHelper.IsCurrentProcessAdministrator() && IsConfigAccessDenied())
        {
            ShowElevationRequiredMessage();
            return false;
        }

        try
        {
            if (!AppManager.Instance.InitApp())
            {
                return false;
            }
        }
        catch (UnauthorizedAccessException) when (!ServiceLib.V2Flux.Security.FileAclHelper.IsCurrentProcessAdministrator())
        {
            ShowElevationRequiredMessage();
            return false;
        }

        AppManager.Instance.WindowDialog = new WindowDialog();
        return true;
    }

    private static bool IsConfigAccessDenied()
    {
        try
        {
            var configDir = Utils.GetConfigPath();
            if (Directory.Exists(configDir))
            {
                try
                {
                    using var enumerator = Directory.EnumerateFileSystemEntries(configDir).GetEnumerator();
                    _ = enumerator.MoveNext();
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
            }

            foreach (var name in new[] { "guiNConfig.json", "guiNDB.db", "v2flux.key" })
            {
                var path = Path.Combine(configDir, name);
                try
                {
                    // Do not gate on File.Exists: on Windows File.Exists swallows ERROR_ACCESS_DENIED
                    // and returns false when guiConfigs/ is protected by High MIC or Admin-only ACL.
                    using var _ = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                }
                catch (UnauthorizedAccessException)
                {
                    return true;
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
            }
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void ShowElevationRequiredMessage()
    {
        const string title = "v2Flux";
        var isRu = string.Equals(System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "ru", StringComparison.OrdinalIgnoreCase);
        var message = isRu
            ? "Файлы конфигурации v2Flux защищены от доступа без прав Администратора.\n\nЗапустите v2Flux от имени Администратора."
            : "v2Flux configuration files are protected from non-administrator access.\n\nPlease run v2Flux as Administrator.";
        if (OperatingSystem.IsWindows())
        {
            _ = MessageBoxW(IntPtr.Zero, message, title, 0x00000030u); // MB_OK | MB_ICONWARNING
        }
        else
        {
            Console.Error.WriteLine(message);
            Logging.SaveLog($"Program: {message}");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string lpText, string lpCaption, uint uType);

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
           .UsePlatformDetect()
           .With(new SkiaOptions { MaxGpuResourceSizeBytes = 10 * 1024 * 1024 })
           //.WithInterFont()
           .WithFontByDefault()
#if DEBUG
           .WithDeveloperTools()
#endif
           .LogToTrace()
           .UseReactiveUI(_ => { });

        if (OperatingSystem.IsMacOS())
        {
            var showInDock = Design.IsDesignMode || ConfigTextHandler.Config.UiItem.MacOSShowInDock;
            builder = builder.With(new MacOSPlatformOptions { ShowInDock = showInDock });
        }

        return builder;
    }
}
