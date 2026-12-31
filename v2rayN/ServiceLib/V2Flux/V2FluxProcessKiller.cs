#nullable enable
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
        "launchd",
        "windowserver",
        "loginwindow",
        "finder",
        "mdnsresponder",
        "configd",
        "coreaudiod",
        "kernel_task"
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

    public static (bool Success, string Message) TryKillByPid(int pid, string? expectedName = null)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
        {
            return (false, "Завершение этого PID запрещено.");
        }
        var normalizedExpected = NormalizeProcessName(expectedName);
        if (!string.IsNullOrEmpty(normalizedExpected) && IsProtectedProcessName(normalizedExpected))
        {
            return (false, $"Завершение системного или служебного процесса «{normalizedExpected}» заблокировано.");
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            var actualName = NormalizeProcessName(proc.ProcessName);
            if (IsProtectedProcessName(actualName))
            {
                return (false, $"Завершение системного или служебного процесса «{actualName}» заблокировано.");
            }
            if (!string.IsNullOrEmpty(normalizedExpected) && !ProcessNameMatches(actualName, normalizedExpected))
            {
                return (false, $"PID {pid} больше не принадлежит процессу «{normalizedExpected}».");
            }
            if (proc.HasExited)
            {
                return (false, $"Процесс PID {pid} уже завершён.");
            }
            proc.Kill(entireProcessTree: true);
            return (true, $"Процесс «{actualName}» (PID {pid}) завершён.");
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"V2FluxProcessKiller: failed to kill pid {pid}: {ex.GetType().Name}");
            return (false, $"Не удалось завершить процесс PID {pid}: {ex.Message}");
        }
    }

    internal static bool ProcessNameMatches(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        // Linux /proc/<pid>/comm and macOS Darwin p_comm truncate process names to 15 characters.
        return (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            && expected.Length > 15
            && string.Equals(actual, expected[..15], StringComparison.OrdinalIgnoreCase);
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
            if (processes.Length == 0 && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && normalized.Length > 15)
            {
                processes = Process.GetProcessesByName(normalized[..15]);
            }
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"V2FluxProcessKiller: failed to enumerate '{normalized}': {ex.GetType().Name}");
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
                    if (!ProcessNameMatches(NormalizeProcessName(proc.ProcessName), normalized))
                    {
                        continue;
                    }
                    if (OperatingSystem.IsLinux() && normalized.Length > 15)
                    {
                        var exeName = TryReadLinuxExeName(proc.Id);
                        if (!string.IsNullOrEmpty(exeName) && !string.Equals(exeName, normalized, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                    }
                    proc.Kill(entireProcessTree: true);
                    killed++;
                }
                catch (Exception ex)
                {
                    errors++;
                    Logging.SaveLog($"V2FluxProcessKiller: failed to kill '{normalized}' (pid {SafePid(proc)}): {ex.GetType().Name}");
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

    private static string? TryReadLinuxExeName(int pid)
    {
        try
        {
            var target = File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: true)?.FullName;
            return string.IsNullOrEmpty(target) ? null : NormalizeProcessName(target);
        }
        catch
        {
            return null;
        }
    }

    private static int SafePid(Process proc)
    {
        try { return proc.Id; }
        catch { return -1; }
    }
}
