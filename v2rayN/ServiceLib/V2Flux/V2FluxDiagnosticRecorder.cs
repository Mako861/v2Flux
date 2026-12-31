#nullable enable
namespace ServiceLib.V2Flux;

public sealed record DiagnosticEvent(DateTime TimestampUtc, string Category, string Message);

/// <summary>
/// Thread-safe bounded ring buffer recording recent v2Flux runtime failures and
/// core config validation outputs so diagnostic exports can explain every failure.
/// All dynamic text is sanitized at export time before leaving the process.
/// </summary>
public static class V2FluxDiagnosticRecorder
{
    private const int MaxEvents = 200;
    private const int MaxValidationLines = 40;
    private static readonly object Sync = new();
    private static readonly Queue<DiagnosticEvent> Events = new();

    private static string? _lastValidationCore;
    private static int? _lastValidationExitCode;
    private static DateTime? _lastValidationUtc;
    private static List<string> _lastValidationLines = [];

    public static void Record(string category, string message)
    {
        if (string.IsNullOrWhiteSpace(category) && string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (Sync)
        {
            if (Events.Count >= MaxEvents)
            {
                Events.Dequeue();
            }
            Events.Enqueue(new DiagnosticEvent(DateTime.UtcNow, category.Trim(), (message ?? string.Empty).Trim()));
        }
    }

    public static IReadOnlyList<DiagnosticEvent> Snapshot()
    {
        lock (Sync)
        {
            return Events.ToArray();
        }
    }

    public static void RecordValidationFailure(string coreType, int? exitCode, IReadOnlyList<string> outputLines)
    {
        var lines = outputLines
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Take(MaxValidationLines)
            .ToList();

        lock (Sync)
        {
            _lastValidationCore = coreType;
            _lastValidationExitCode = exitCode;
            _lastValidationUtc = DateTime.UtcNow;
            _lastValidationLines = lines;

            if (Events.Count >= MaxEvents)
            {
                Events.Dequeue();
            }
            var summary = lines.Count > 0 ? lines[^1] : "no validator output";
            if (summary.Length > 240)
            {
                summary = summary[..240];
            }
            Events.Enqueue(new DiagnosticEvent(
                DateTime.UtcNow,
                "validation-fail",
                $"{coreType} exit={exitCode?.ToString() ?? "n/a"}: {summary}"));
        }
    }

    public static void RecordValidationSuccess(string coreType)
    {
        lock (Sync)
        {
            if (string.Equals(_lastValidationCore, coreType, StringComparison.OrdinalIgnoreCase))
            {
                _lastValidationCore = null;
                _lastValidationExitCode = null;
                _lastValidationUtc = null;
                _lastValidationLines = [];
            }

            if (Events.Count >= MaxEvents)
            {
                Events.Dequeue();
            }
            Events.Enqueue(new DiagnosticEvent(DateTime.UtcNow, "validation-ok", $"{coreType} config OK"));
        }
    }

    public static (string? CoreType, int? ExitCode, DateTime? TimestampUtc, IReadOnlyList<string> Lines) GetLastValidationFailure()
    {
        lock (Sync)
        {
            return (_lastValidationCore, _lastValidationExitCode, _lastValidationUtc, _lastValidationLines.ToArray());
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Events.Clear();
            _lastValidationCore = null;
            _lastValidationExitCode = null;
            _lastValidationUtc = null;
            _lastValidationLines = [];
        }
    }
}
