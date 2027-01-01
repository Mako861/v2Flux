#nullable enable
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ServiceLib.V2Flux;

public sealed record ProcessMemoryEntry(string ProcessName, long? Bytes);

public sealed record ProcessMemorySnapshot(
    ProcessMemoryEntry Ui,
    ProcessMemoryEntry Xray,
    ProcessMemoryEntry Mihomo,
    long TotalBytes);

/// <summary>
/// Reads process working set / RSS using O(1) per-process OS calls without
/// enumerating system processes or calling <see cref="Process.Refresh"/>.
/// </summary>
public static class ProcessMemoryMonitor
{
    private const double BytesPerMiB = 1024d * 1024d;
    private const double BytesPerGiB = 1024d * 1024d * 1024d;

    public static long? TryReadWorkingSetBytes(int pid, nint handle = 0)
    {
        if (pid <= 0)
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            return TryReadWindowsWorkingSetBytes(pid, handle);
        }

        if (OperatingSystem.IsLinux())
        {
            return TryReadLinuxRssBytes(pid);
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            var ws = proc.WorkingSet64;
            return ws > 0 ? ws : null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or Win32Exception)
        {
            return null;
        }
    }

    internal static long? ParseLinuxStatmRssBytes(string statmContent, int pageSize)
    {
        if (string.IsNullOrWhiteSpace(statmContent) || pageSize <= 0)
        {
            return null;
        }

        var parts = statmContent.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rssPages)
            || rssPages < 0)
        {
            return null;
        }

        var privatePages = rssPages;
        if (parts.Length >= 3
            && long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sharedPages)
            && sharedPages >= 0
            && sharedPages <= rssPages)
        {
            privatePages = rssPages - sharedPages;
        }

        if (privatePages > long.MaxValue / pageSize)
        {
            return null;
        }

        return privatePages * pageSize;
    }

    public static string FormatMemory(long? bytes, string unitMb, string unitGb)
    {
        if (bytes is null or <= 0)
        {
            return "–";
        }

        var value = bytes.Value;
        if (value >= BytesPerGiB)
        {
            return string.Format(CultureInfo.CurrentCulture, "{0:0.00} {1}", value / BytesPerGiB, unitGb);
        }

        return string.Format(CultureInfo.CurrentCulture, "{0:0.0} {1}", value / BytesPerMiB, unitMb);
    }

    private static long? TryReadLinuxRssBytes(int pid)
    {
        try
        {
            var content = File.ReadAllText($"/proc/{pid}/statm");
            return ParseLinuxStatmRssBytes(content, Environment.SystemPageSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static long? TryReadWindowsWorkingSetBytes(int pid, nint handle)
    {
        try
        {
            var targetHandle = pid == Environment.ProcessId ? GetCurrentProcess() : handle;
            if (targetHandle == 0)
            {
                return null;
            }

            var sizeEx2 = (uint)Marshal.SizeOf<ProcessMemoryCountersEx2>();
            var countersEx2 = new ProcessMemoryCountersEx2 { cb = sizeEx2 };
            if (K32GetProcessMemoryInfo(targetHandle, out countersEx2, sizeEx2))
            {
                var privateWs = (ulong)countersEx2.PrivateWorkingSetSize;
                if (privateWs is > 0 and <= long.MaxValue)
                {
                    return (long)privateWs;
                }
            }

            var size = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>();
            var counters = new ProcessMemoryCountersEx { cb = size };
            if (!K32GetProcessMemoryInfo(targetHandle, out counters, size))
            {
                return null;
            }

            var workingSet = (ulong)counters.WorkingSetSize;
            return workingSet is > 0 and <= long.MaxValue ? (long)workingSet : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or Win32Exception)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(
        nint process,
        out ProcessMemoryCountersEx ppsmemCounters,
        uint cb);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(
        nint process,
        out ProcessMemoryCountersEx2 ppsmemCounters,
        uint cb);
}
