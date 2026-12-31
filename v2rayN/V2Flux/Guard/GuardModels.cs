namespace V2Flux.Guard;

public enum GuardAction
{
    Direct,
    Reject
}

public enum GuardMatchKind
{
    ProcessPathRegex,
    ProcessNameRegex,
    ProcessPathExact,
    Geosite,
    DomainSuffix,
    DomainFull,
    Geoip,
    IpCidr
}

public sealed record GuardRuleEntry(
    string Id,
    string Category,
    GuardMatchKind Kind,
    string Pattern,
    GuardAction Action,
    string? Description = null,
    bool NoResolve = false);

public sealed record GuardDnsPolicyEntry(
    string Match,
    string Target);

public sealed record GuardPublisherRule(
    string PublisherPattern,
    GuardAction Action,
    string Category);

public sealed record GuardProviderContribution(
    IReadOnlyList<GuardRuleEntry> Rules,
    IReadOnlyList<GuardDnsPolicyEntry> DnsPolicies,
    IReadOnlyList<GuardPublisherRule> Publishers,
    IReadOnlyList<string>? DisabledRuleIds = null)
{
    public static GuardProviderContribution Empty { get; } = new([], [], []);
}

public sealed record GuardSnapshot(
    IReadOnlyList<GuardRuleEntry> Rules,
    IReadOnlyList<GuardDnsPolicyEntry> DnsPolicies,
    IReadOnlyList<GuardPublisherRule> Publishers,
    string Version,
    DateTimeOffset? ManifestUpdatedAtUtc)
{
    public static GuardSnapshot Empty { get; } = new([], [], [], "0", null);
}

public interface IGuardRuleProvider
{
    string Name { get; }
    int Priority { get; }
    GuardProviderContribution GetContribution();
}

public static class GuardDnsTargets
{
    public const string DirectDnsSentinel = "DIRECT_DNS";
    public const string Refused = "rcode://refused";
}
