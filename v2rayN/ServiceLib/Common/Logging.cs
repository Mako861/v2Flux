using NLog;
using NLog.Config;
using NLog.Targets;
using ServiceLib.V2Flux;
using System.Globalization;
using System.Text;

namespace ServiceLib.Common;

public class Logging
{
    private static readonly Logger _logger1 = LogManager.GetLogger("Log1");
    private static readonly Logger _logger2 = LogManager.GetLogger("Log2");
    private static Timer? _retentionTimer;
    private static int _trimRunning;
    private static long _writtenSinceTrim;
    private static string _activeLogFileName = string.Empty;
    private const long MaxTotalLogBytes = 50L * 1024 * 1024;
    private const long TrimTriggerBytes = 1024 * 1024;

    public static void Setup()
    {
        _activeLogFileName = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".txt";
        LoggingConfiguration config = new();
        FileTarget fileTarget = new();
        config.AddTarget("file", fileTarget);
        fileTarget.Layout = "${longdate}-${level:uppercase=true} ${message}";
        fileTarget.FileName = Utils.GetLogPath(_activeLogFileName);
        fileTarget.ArchiveAboveSize = 10L * 1024 * 1024;
        fileTarget.MaxArchiveFiles = 4;
        config.LoggingRules.Add(new LoggingRule("*", LogLevel.Debug, fileTarget));
        LogManager.Configuration = config;
        TrimLogDirectory();
        var timer = new Timer(_ => QueueTrim(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        Interlocked.Exchange(ref _retentionTimer, timer)?.Dispose();
    }

    public static void LoggingEnabled(bool enable)
    {
        if (enable)
        {
            LogManager.ResumeLogging();
        }
        else
        {
            LogManager.SuspendLogging();
        }
    }

    private static void TrimLogDirectory()
    {
        try
        {
            var active = string.IsNullOrEmpty(_activeLogFileName)
                ? DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".txt"
                : _activeLogFileName;
            GuiLogRetention.Trim(Utils.GetLogPath(), MaxTotalLogBytes, active);
        }
        catch
        {
            // Log retention must never prevent the application from starting or running.
        }
    }

    private static void QueueTrim()
    {
        if (Interlocked.CompareExchange(ref _trimRunning, 1, 0) != 0)
        {
            return;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { TrimLogDirectory(); }
            finally { Interlocked.Exchange(ref _trimRunning, 0); }
        });
    }

    private static void TrackWrite(string message)
    {
        if (Interlocked.Add(ref _writtenSinceTrim, Encoding.UTF8.GetByteCount(message) + 64) < TrimTriggerBytes)
        {
            return;
        }
        Interlocked.Exchange(ref _writtenSinceTrim, 0);
        QueueTrim();
    }

    public static void SaveLog(string strContent)
    {
        if (!LogManager.IsLoggingEnabled())
        {
            return;
        }

        var message = LogRedactor.Redact(strContent);
        _logger1.Info(message);
        TrackWrite(message);
    }

    public static void SaveLog(string strTitle, Exception ex)
    {
        if (!LogManager.IsLoggingEnabled())
        {
            return;
        }

        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            var message = LogRedactor.Redact($"{strTitle}, {current.GetType().Name}: {current.Message}");
            var stack = LogRedactor.Redact(current.StackTrace, preserveTypeNames: true);
            if (ReferenceEquals(current, ex)) _logger2.Debug(message);
            else _logger2.Error(message);
            _logger2.Debug(stack);
            TrackWrite(message);
            TrackWrite(stack);
        }
    }
}
