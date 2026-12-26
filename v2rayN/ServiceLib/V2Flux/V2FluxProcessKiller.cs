using System.Diagnostics;

namespace ServiceLib.V2Flux;

/// <summary>
/// Safely terminates an OS process selected from Active Connections,
/// refusing to kill critical system processes or v2Flux's own stack.
/// </summary>
public static class V2FluxProcessKiller
{
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "v2flux",
        "v2rayn",
        "xray",
        "mihomo",
        "sing-box",
        "singbox",
        "system",
        "idle",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "lsass",
        "services",
        "svchost",
        "dwm",
        "explorer",
        "systemd",
        "init",
        "launchd"
    };

    public static string NormalizeProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return string.Empty;
        }
        var trimmed = processName.Trim().Trim('"');
        var sep = trimmed.LastIndexOfAny(['/', '\\']);
        var name = sep >= 0 ? trimmed[(sep + 1)..] : trimmed;
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }
        return name.Trim();
    }

    public static bool IsProtectedProcessName(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
        {
            return true;
        }
        if (ProtectedNames.Contains(normalized))
        {
            return true;
        }
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            var selfName = NormalizeProcessName(Environment.ProcessPath);
            if (normalized.Equals(selfName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static (bool Success, int KilledCount, string Message) TryKillByName(string? processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
        {
            return (false, 0, "Имя процесса не определено.");
        }
        if (IsProtectedProcessName(normalized))
        {
            return (false, 0, $"Завершение системного или служебного процесса «{normalized}» заблокировано.");
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(normalized);
        }
        catch (Exception ex)
        {
            return (false, 0, $"Не удалось найти процесс «{normalized}»: {ex.Message}");
        }

        if (processes.Length == 0)
        {
            return (false, 0, $"Процесс «{normalized}» уже не запущен.");
        }

        var killed = 0;
        var errors = 0;
        var selfPid = Environment.ProcessId;
        foreach (var proc in processes)
        {
            using (proc)
            {
                try
                {
                    if (proc.Id == selfPid || proc.HasExited)
                    {
                        continue;
                    }
                    proc.Kill(entireProcessTree: true);
                    killed++;
                }
                catch
                {
                    errors++;
                }
            }
        }

        if (killed > 0)
        {
            var suffix = errors > 0 ? $" (ошибок доступа: {errors})" : string.Empty;
            return (true, killed, $"Процесс «{normalized}» завершён (экземпляров: {killed}){suffix}.");
        }
        return (false, 0, $"Не удалось завершить процесс «{normalized}». Возможно, требуются права администратора.");
    }
}
