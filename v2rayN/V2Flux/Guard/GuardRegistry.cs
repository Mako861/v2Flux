namespace V2Flux.Guard;

/// <summary>
/// Thread-safe extensible registry merging guard rule contributions from any
/// registered <see cref="IGuardRuleProvider"/> (built-in baseline, signed manifest
/// updates, signature auto-detector, or future custom providers).
/// </summary>
public sealed class GuardRegistry
{
    private readonly object _lock = new();
    private readonly List<IGuardRuleProvider> _providers = [];
    private string _version = BuiltInGuardRuleProvider.BuiltInVersion;
    private DateTimeOffset? _manifestUpdatedAtUtc;
    private GuardSnapshot? _cached;

    public event Action? Changed;

    public GuardRegistry(bool registerBuiltIn = true)
    {
        if (registerBuiltIn)
        {
            _providers.Add(new BuiltInGuardRuleProvider());
        }
    }

    public static GuardRegistry Default { get; } = new(registerBuiltIn: true);

    public void Register(IGuardRuleProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_lock)
        {
            _providers.RemoveAll(p => string.Equals(p.Name, provider.Name, StringComparison.OrdinalIgnoreCase));
            _providers.Add(provider);
            _cached = null;
        }
        Changed?.Invoke();
    }

    public void NotifyProviderUpdated(string? version = null, DateTimeOffset? manifestUpdatedAtUtc = null)
    {
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(version))
            {
                _version = version;
            }
            if (manifestUpdatedAtUtc.HasValue)
            {
                _manifestUpdatedAtUtc = manifestUpdatedAtUtc;
            }
            _cached = null;
        }
        Changed?.Invoke();
    }

    public GuardSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            if (_cached is not null)
            {
                return _cached;
            }

            var orderedProviders = _providers.OrderBy(p => p.Priority).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var allRules = new List<GuardRuleEntry>();
            var disabledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dnsMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var publisherMap = new Dictionary<string, GuardPublisherRule>(StringComparer.OrdinalIgnoreCase);

            foreach (var provider in orderedProviders)
            {
                var contribution = provider.GetContribution();
                allRules.AddRange(contribution.Rules);
                if (contribution.DisabledRuleIds is { Count: > 0 })
                {
                    foreach (var id in contribution.DisabledRuleIds)
                    {
                        if (!string.IsNullOrWhiteSpace(id))
                        {
                            disabledIds.Add(id);
                        }
                    }
                }
                foreach (var policy in contribution.DnsPolicies)
                {
                    if (!string.IsNullOrWhiteSpace(policy.Match) && !string.IsNullOrWhiteSpace(policy.Target))
                    {
                        dnsMap[policy.Match] = policy.Target;
                    }
                }
                foreach (var pub in contribution.Publishers)
                {
                    if (!string.IsNullOrWhiteSpace(pub.PublisherPattern))
                    {
                        publisherMap[pub.PublisherPattern] = pub;
                    }
                }
            }

            // Deduplicate by (Kind, Pattern), excluding suppressed IDs and keeping Reject-winning entry.
            var dedupedRules = new List<GuardRuleEntry>();
            var seen = new Dictionary<(GuardMatchKind Kind, string Pattern), int>();
            foreach (var rule in allRules)
            {
                if (string.IsNullOrWhiteSpace(rule.Pattern) || disabledIds.Contains(rule.Id))
                {
                    continue;
                }
                var key = (rule.Kind, rule.Pattern.ToLowerInvariant());
                if (seen.TryGetValue(key, out var existingIndex))
                {
                    if (rule.Action == GuardAction.Reject && dedupedRules[existingIndex].Action != GuardAction.Reject)
                    {
                        dedupedRules[existingIndex] = rule;
                    }
                    continue;
                }
                seen[key] = dedupedRules.Count;
                dedupedRules.Add(rule);
            }

            // Emit Reject before Direct; within the same action, emit process matchers before domain/geoip matchers.
            var sortedRules = dedupedRules
                .OrderBy(r => r.Action == GuardAction.Reject ? 0 : 1)
                .ThenBy(r => GetKindOrder(r.Kind))
                .ToList();

            var dnsPolicies = dnsMap
                .Select(kv => new GuardDnsPolicyEntry(kv.Key, kv.Value))
                .ToList();

            _cached = new GuardSnapshot(sortedRules, dnsPolicies, [.. publisherMap.Values], _version, _manifestUpdatedAtUtc);
            return _cached;
        }
    }

    private static int GetKindOrder(GuardMatchKind kind) => kind switch
    {
        GuardMatchKind.ProcessPathExact => 0,
        GuardMatchKind.ProcessNameRegex => 1,
        GuardMatchKind.ProcessPathRegex => 2,
        GuardMatchKind.DomainFull => 3,
        GuardMatchKind.DomainSuffix => 4,
        GuardMatchKind.Geosite => 5,
        GuardMatchKind.IpCidr => 6,
        GuardMatchKind.Geoip => 7,
        _ => 99
    };
}
