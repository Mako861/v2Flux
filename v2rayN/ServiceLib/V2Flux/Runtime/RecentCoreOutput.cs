#nullable enable
using System.Collections.Concurrent;

namespace ServiceLib.V2Flux.Runtime;

internal sealed class RecentCoreOutput
{
    private const int Limit = 80;
    private readonly ConcurrentQueue<string> _lines = new();

    internal void Add(string line)
    {
        _lines.Enqueue(line);
        while (_lines.Count > Limit && _lines.TryDequeue(out _))
        {
        }
    }

    internal string GetOutput()
    {
        var lines = _lines.ToArray();
        return lines.Length == 0 ? "(no output captured)" : string.Join(Environment.NewLine, lines);
    }
}
