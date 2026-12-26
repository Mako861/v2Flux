using System.Runtime.InteropServices;

namespace v2rayN.Desktop.Common;

/// <summary>
/// Registers the desktop executable with Windows Restart Manager so that if the app
/// is still running when Windows shuts down, restarts, or installs updates, Windows
/// automatically relaunches it on the next sign-in even when AutoRun is disabled.
/// </summary>
internal static class V2FluxWindowsRestartManager
{
    private const uint RESTART_NO_CRASH = 0x1;
    private const uint RESTART_NO_HANG = 0x2;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? pwzCommandline, uint dwFlags);

    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRestart();

    public static void RegisterForOsShutdownRestart()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var hr = RegisterApplicationRestart(string.Empty, RESTART_NO_CRASH | RESTART_NO_HANG);
            if (hr != 0)
            {
                Logging.SaveLog($"V2FluxWindowsRestartManager: RegisterApplicationRestart returned 0x{hr:X8}");
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxWindowsRestartManager.RegisterForOsShutdownRestart", ex);
        }
    }

    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            _ = UnregisterApplicationRestart();
        }
        catch (Exception ex)
        {
            Logging.SaveLog("V2FluxWindowsRestartManager.Unregister", ex);
        }
    }
}
