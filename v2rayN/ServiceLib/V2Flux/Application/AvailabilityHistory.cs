#nullable enable
namespace ServiceLib.V2Flux.Application;

internal sealed record AvailabilitySample(string ProfileId, long Generation,
    DateTimeOffset CheckedAt, AvailabilityCheckResult Result);

// The most recent probe wins, even when two checks run for the same profile.
internal sealed class AvailabilityHistory
{
    private readonly Lock _gate = new();
    private long _revision;
    private AvailabilitySample? _last;

    internal long Begin()
    {
        lock (_gate) return ++_revision;
    }

    internal bool IsLatest(long revision)
    {
        lock (_gate) return revision == _revision;
    }

    internal bool TryRecord(long revision, AvailabilitySample sample, long currentGeneration)
    {
        lock (_gate)
        {
            if (revision != _revision || sample.Generation != currentGeneration)
            {
                return false;
            }
            _last = sample;
            return true;
        }
    }

    internal AvailabilitySample? ForProfile(string profileId, long generation)
    {
        lock (_gate)
            return _last?.ProfileId == profileId && _last.Generation == generation ? _last : null;
    }
}
