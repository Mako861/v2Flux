using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using V2Flux.Core;

namespace V2Flux.Guard;

public interface IProcessSignatureInspector
{
    string? GetPublisherSubject(string filePath);
}

public sealed class DefaultProcessSignatureInspector : IProcessSignatureInspector
{
    public string? GetPublisherSubject(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (!VerifyWindowsAuthenticodeOffline(filePath))
                {
                    return null;
                }
                // Local PE Authenticode header read (signature already verified offline via WinVerifyTrust).
                #pragma warning disable SYSLIB0057
                using var cert = X509Certificate.CreateFromSignedFile(filePath);
                #pragma warning restore SYSLIB0057
                return cert.Subject;
            }
            catch
            {
                return null;
            }
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                if (!VerifyMacOsCodeSignature(filePath))
                {
                    return null;
                }
                using var process = Process.Start(new ProcessStartInfo
                {
                    FileName = "/usr/bin/codesign",
                    ArgumentList = { "-dv", "--verbose=2", filePath },
                    RedirectStandardError = true,
                    RedirectStandardOutput = false,
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                if (process is null) return null;
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(3000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return null;
                }
                var stderr = stderrTask.GetAwaiter().GetResult();
                foreach (var line in stderr.Split('\n'))
                {
                    if (line.StartsWith("Authority=", StringComparison.Ordinal))
                    {
                        return line["Authority=".Length..].Trim();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static bool VerifyMacOsCodeSignature(string filePath)
    {
        using var verify = Process.Start(new ProcessStartInfo
        {
            FileName = "/usr/bin/codesign",
            ArgumentList = { "--verify", "--strict", filePath },
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (verify is null) return false;
        var outTask = verify.StandardOutput.ReadToEndAsync();
        var errTask = verify.StandardError.ReadToEndAsync();
        if (!verify.WaitForExit(3000))
        {
            try { verify.Kill(entireProcessTree: true); } catch { }
            return false;
        }
        _ = outTask.GetAwaiter().GetResult();
        _ = errTask.GetAwaiter().GetResult();
        return verify.ExitCode == 0;
    }

    // Offline WinVerifyTrust constants: zero network revocation checks (WTD_REVOKE_NONE +
    // WTD_REVOCATION_CHECK_NONE + WTD_CACHE_ONLY_URL_RETRIEVAL).
    private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdRevocationCheckNone = 0x00000010;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        public IntPtr FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfoPtr;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProvFlags;
        public uint UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid pgActionId, ref WinTrustData pWvtData);

    private static bool VerifyWindowsAuthenticodeOffline(string filePath)
    {
        var filePathPtr = IntPtr.Zero;
        var fileInfoPtr = IntPtr.Zero;
        var stateOpen = false;
        var trustData = new WinTrustData();
        try
        {
            filePathPtr = Marshal.StringToCoTaskMemUni(filePath);
            var fileInfo = new WinTrustFileInfo
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                FilePath = filePathPtr
            };
            fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, fDeleteOld: false);

            trustData = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceFile,
                FileInfoPtr = fileInfoPtr,
                StateAction = WtdStateActionVerify,
                ProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval
            };
            stateOpen = true;
            var status = WinVerifyTrust(new IntPtr(-1), WintrustActionGenericVerifyV2, ref trustData);
            return status == 0;
        }
        finally
        {
            if (stateOpen)
            {
                trustData.StateAction = WtdStateActionClose;
                try { _ = WinVerifyTrust(new IntPtr(-1), WintrustActionGenericVerifyV2, ref trustData); } catch { }
            }
            if (fileInfoPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(fileInfoPtr);
            if (filePathPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePathPtr);
        }
    }
}

/// <summary>
/// Reactive, cached Authenticode / codesign auto-detector. Checks each executable
/// once per (path, length, lastWriteTimeUtc) tuple so CPU overhead stays near zero.
/// Discovered paths are fed into <see cref="GuardRegistry"/> as exact PROCESS-PATH rules.
/// </summary>
public sealed class ProcessSignatureGuardService : IGuardRuleProvider, IDisposable
{
    private const int MaxCacheEntries = 4096;

    private readonly record struct SignatureCacheEntry(long Length, DateTime LastWriteTimeUtc, string? Subject);

    private static readonly string[] WindowsSystemSkipPrefixes = BuildWindowsSystemSkipPrefixes();

    private static string[] BuildWindowsSystemSkipPrefixes()
    {
        var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(winDir))
        {
            winDir = @"C:\Windows";
        }
        winDir = winDir.TrimEnd('\\', '/');
        return
        [
            $@"{winDir}\System32\",
            $@"{winDir}\SysWOW64\",
            $@"{winDir}\WinSxS\"
        ];
    }

    private static readonly HashSet<string> WindowsSystemAllowNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "mracsvc.exe"
    };

    private readonly GuardRegistry _registry;
    private readonly GuardHitLog _hitLog;
    private readonly IProcessSignatureInspector _inspector;
    private readonly Func<Task>? _onNewDetectionAsync;
    private readonly ConcurrentDictionary<string, SignatureCacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, GuardRuleEntry> _detectedRules = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _seenPidsLock = new();
    private readonly Dictionary<int, DateTime?> _seenPids = [];
    private readonly object _debounceLock = new();
    private CancellationTokenSource? _reloadDebounceCts;
    private readonly TimeSpan _reloadDebounceDelay = TimeSpan.FromSeconds(2);
    private readonly object _timerLock = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private volatile bool _enabled = true;
    private volatile bool _disposed;

    public string Name => "signature-auto-detect";
    public int Priority => 300;

    public ProcessSignatureGuardService(
        GuardRegistry registry,
        GuardHitLog hitLog,
        IProcessSignatureInspector? inspector = null,
        Func<Task>? onNewDetectionAsync = null)
    {
        _registry = registry;
        _hitLog = hitLog;
        _inspector = inspector ?? new DefaultProcessSignatureInspector();
        _onNewDetectionAsync = onNewDetectionAsync;
    }

    public bool IsEnabled => _enabled;
    public int CacheCount => _cache.Count;
    public int DetectedPathsCount => _detectedRules.Count;

    public GuardProviderContribution GetContribution()
    {
        if (!_enabled || _detectedRules.IsEmpty)
        {
            return GuardProviderContribution.Empty;
        }
        return new GuardProviderContribution([.. _detectedRules.Values], [], []);
    }

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled) return;
        _enabled = enabled;
        _registry.NotifyProviderUpdated();
    }

    public void ClearCache()
    {
        _cache.Clear();
        lock (_seenPidsLock)
        {
            _seenPids.Clear();
        }
    }

    public void StartBackgroundScan(TimeSpan? interval = null)
    {
        lock (_timerLock)
        {
            if (_disposed || _loopTask is not null) return;
            _cts = new CancellationTokenSource();
            var period = interval ?? TimeSpan.FromSeconds(15);
            _loopTask = Task.Run(() => ScanLoopAsync(period, _cts.Token));
        }
    }

    public int InspectRunningProcesses()
    {
        if (!_enabled) return 0;
        var paths = new List<string>();
        var currentPids = new HashSet<int>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var pid = proc.Id;
                currentPids.Add(pid);
                var startTimeUtc = TryGetProcessStartTimeUtc(proc);
                bool isNew;
                lock (_seenPidsLock)
                {
                    if (!_seenPids.TryGetValue(pid, out var prevStart))
                    {
                        _seenPids[pid] = startTimeUtc;
                        isNew = true;
                    }
                    else if (prevStart.HasValue && startTimeUtc.HasValue && prevStart.Value != startTimeUtc.Value)
                    {
                        _seenPids[pid] = startTimeUtc;
                        isNew = true;
                    }
                    else
                    {
                        if (!prevStart.HasValue && startTimeUtc.HasValue)
                        {
                            _seenPids[pid] = startTimeUtc;
                        }
                        isNew = false;
                    }
                }
                if (!isNew)
                {
                    continue;
                }
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(path))
                {
                    paths.Add(path);
                }
            }
            catch
            {
                // Access denied on protected system processes is expected; PID stays cached.
            }
            finally
            {
                proc.Dispose();
            }
        }
        lock (_seenPidsLock)
        {
            var exited = _seenPids.Keys.Where(pid => !currentPids.Contains(pid)).ToList();
            foreach (var pid in exited)
            {
                _seenPids.Remove(pid);
            }
        }
        return InspectPaths(paths);
    }

    private static DateTime? TryGetProcessStartTimeUtc(Process proc)
    {
        try
        {
            return proc.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;
        }
    }

    public int InspectPaths(IEnumerable<string> paths)
    {
        if (!_enabled) return 0;
        var publishers = _registry.GetSnapshot().Publishers;
        if (publishers.Count == 0) return 0;

        var added = 0;
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || ShouldSkipSystemPath(rawPath))
            {
                continue;
            }
            if (_detectedRules.ContainsKey(rawPath))
            {
                continue;
            }

            long length = 0;
            DateTime mtime = DateTime.MinValue;
            try
            {
                var info = new FileInfo(rawPath);
                if (!info.Exists) continue;
                length = info.Length;
                mtime = info.LastWriteTimeUtc;
            }
            catch
            {
                continue;
            }

            string? subject;
            if (_cache.TryGetValue(rawPath, out var cached)
                && cached.Length == length
                && cached.LastWriteTimeUtc == mtime)
            {
                subject = cached.Subject;
            }
            else
            {
                subject = _inspector.GetPublisherSubject(rawPath);
                if (_cache.Count >= MaxCacheEntries)
                {
                    _cache.Clear();
                }
                _cache[rawPath] = new SignatureCacheEntry(length, mtime, subject);
            }

            if (string.IsNullOrWhiteSpace(subject)) continue;

            var matched = publishers.FirstOrDefault(p => MatchesPublisher(subject, p.PublisherPattern));
            if (matched is null) continue;

            var normalized = RuleValueUtil.NormalizeProcessPath(rawPath);
            if (XrayRuleConverter.HasUnsafeLineCharacters(normalized) || normalized.Contains(','))
            {
                continue;
            }
            var rule = new GuardRuleEntry(
                $"sig:{normalized}",
                matched.Category,
                GuardMatchKind.ProcessPathExact,
                normalized,
                matched.Action,
                $"Signed by {matched.PublisherPattern}");

            if (_detectedRules.TryAdd(rawPath, rule))
            {
                added++;
                _hitLog.Record("signature", rawPath, matched.Action == GuardAction.Reject ? "REJECT" : "DIRECT", matched.Category);
            }
        }

        if (added > 0)
        {
            _registry.NotifyProviderUpdated();
            ScheduleDebouncedReload();
        }
        return added;
    }

    internal static bool MatchesPublisher(string subject, string pattern)
    {
        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }
        // Parse X.500 DN attributes (O=, CN=) when present so matching only checks
        // organization/common-name values instead of arbitrary subject substrings.
        var sawDnAttr = false;
        foreach (var part in subject.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string? val = null;
            if (part.StartsWith("O=", StringComparison.OrdinalIgnoreCase))
            {
                val = part[2..].Trim().Trim('"');
                sawDnAttr = true;
            }
            else if (part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
            {
                val = part[3..].Trim().Trim('"');
                sawDnAttr = true;
            }
            else if (part.IndexOf('=') > 0)
            {
                sawDnAttr = true;
            }
            if (val is not null && val.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        // macOS codesign Authority= line is typically a plain name ("Developer ID Application: ...").
        return !sawDnAttr && subject.Contains(pattern, StringComparison.OrdinalIgnoreCase);
    }

    private void ScheduleDebouncedReload()
    {
        if (_onNewDetectionAsync is null) return;
        CancellationToken token;
        lock (_debounceLock)
        {
            if (_disposed) return;
            _reloadDebounceCts?.Cancel();
            _reloadDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _reloadDebounceCts = cts;
            token = cts.Token;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_reloadDebounceDelay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || _disposed) return;
                await _onNewDetectionAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
                // Best-effort hot-reload
            }
        });
    }

    private async Task ScanLoopAsync(TimeSpan period, CancellationToken ct)
    {
        try
        {
            if (_enabled) InspectRunningProcesses();
            using var timer = new PeriodicTimer(period);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (_enabled) InspectRunningProcesses();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool ShouldSkipSystemPath(string path)
    {
        var fileName = Path.GetFileName(path);
        if (WindowsSystemAllowNames.Contains(fileName))
        {
            return false;
        }
        foreach (var prefix in WindowsSystemSkipPrefixes)
        {
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public void Dispose()
    {
        lock (_debounceLock)
        {
            _disposed = true;
            _reloadDebounceCts?.Cancel();
            _reloadDebounceCts?.Dispose();
            _reloadDebounceCts = null;
        }
        lock (_timerLock)
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }
}
