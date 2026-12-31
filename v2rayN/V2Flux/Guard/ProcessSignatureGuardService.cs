using System.Collections.Concurrent;
using System.Diagnostics;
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
                // Local PE Authenticode header read (no CRL/OCSP network lookup).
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
    private readonly HashSet<int> _seenPids = [];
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
                bool isNew;
                lock (_seenPidsLock)
                {
                    isNew = _seenPids.Add(pid);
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
            _seenPids.IntersectWith(currentPids);
        }
        return InspectPaths(paths);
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

            var matched = publishers.FirstOrDefault(p =>
                subject.Contains(p.PublisherPattern, StringComparison.OrdinalIgnoreCase));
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
