namespace V2Flux.Guard;

/// <summary>
/// Immutable baseline guard ruleset bundled inside v2Flux.
/// Protects the tunnel from Yandex/VK/Mail.ru/MAX/GameCenter traffic and
/// blocks known telemetry domains and anti-cheat background services even
/// when offline or before any manifest update succeeds.
/// </summary>
public sealed class BuiltInGuardRuleProvider : IGuardRuleProvider
{
    public const string BuiltInVersion = "1.0.0";

    private static readonly GuardProviderContribution Contribution = Build();

    public string Name => "builtin";
    public int Priority => 100;

    public GuardProviderContribution GetContribution() => Contribution;

    private static GuardProviderContribution Build()
    {
        var rules = new List<GuardRuleEntry>();
        var dns = new List<GuardDnsPolicyEntry>();

        // --- Telemetry blocking (REJECT + DNS rcode://refused) ---
        string[] telemetrySuffixes =
        [
            "appmetrica.yandex.ru",
            "appmetrica.yandex.net",
            "appmetrica.yandex.com",
            "appmetrica.yango.com",
            "mc.yandex.ru",
            "mc.yandex.net",
            "mc.yandex.com",
            "metrika.yandex.ru",
            "metrika.yandex.net",
            "metrika.yandex.com",
            "yandex-metrica.ru",
            "yandexmetrica.com",
            "webvisor.com",
            "webvisor.org",
            "adfox.ru",
            "adfox.yandex.ru",
            "apptracer.ru",
            "analytics.vk.com",
            "analytics.vk.ru",
            "vk-analytics.ru",
            "log.dzen.ru"
        ];
        foreach (var domain in telemetrySuffixes)
        {
            rules.Add(new($"builtin:tel-suf:{domain}", "telemetry", GuardMatchKind.DomainSuffix, domain, GuardAction.Reject, "Telemetry domain"));
            dns.Add(new($"+.{domain}", GuardDnsTargets.Refused));
        }

        string[] telemetryFull =
        [
            "analytics.mobile.yandex.net",
            "log.strm.yandex.ru",
            "stats.vk-portal.net",
            "sentry.rustore.ru",
            "sentry-ng.g.smailru.net",
            "srch-telemeter10.g.smailru.net"
        ];
        foreach (var domain in telemetryFull)
        {
            rules.Add(new($"builtin:tel-full:{domain}", "telemetry", GuardMatchKind.DomainFull, domain, GuardAction.Reject, "Telemetry endpoint"));
            dns.Add(new(domain, GuardDnsTargets.Refused));
        }

        rules.Add(new(
            "builtin:tel-proc:mracsvc",
            "telemetry",
            GuardMatchKind.ProcessNameRegex,
            @"^mracsvc(?:\.exe)?$",
            GuardAction.Reject,
            "Mail.ru / VK Play anti-cheat service"));

        // --- Yandex ecosystem (DIRECT) ---
        rules.Add(new(
            "builtin:yandex:path",
            "yandex",
            GuardMatchKind.ProcessPathRegex,
            @"(?:AppData[\\/](?:Local|Roaming)(?:[\\/]Programs)?|Program Files(?: \(x86\))?|Applications|opt)[\\/](?:Yandex(?:Browser|Disk\d*|Music|Telemost|\.app|\.Disk)?|Punto Switcher|yandex-browser|yandex-disk|yandex-music)(?:[\\/]|$)",
            GuardAction.Direct,
            "Yandex installation paths"));
        rules.Add(new(
            "builtin:yandex:name",
            "yandex",
            GuardMatchKind.ProcessNameRegex,
            @"^(?:browser|yandexdisk\d*|yadisk|yadesktopstarter|yandextelemost|yandex music|yandex-browser|yandex-disk|yandex-music|punto|yandexwidget)(?:\.exe)?$",
            GuardAction.Direct,
            "Yandex process names"));
        rules.Add(new("builtin:yandex:geosite-yandex", "yandex", GuardMatchKind.Geosite, "yandex", GuardAction.Direct, "Yandex geosite"));
        rules.Add(new("builtin:yandex:geosite-autoru", "yandex", GuardMatchKind.Geosite, "autoru", GuardAction.Direct, "Auto.ru geosite"));

        string[] yandexFallbackDomains =
        [
            "yandex.net",
            "yastatic.net",
            "yandexcloud.net",
            "ya.ru",
            "yadi.sk"
        ];
        foreach (var domain in yandexFallbackDomains)
        {
            rules.Add(new($"builtin:yandex:fb:{domain}", "yandex", GuardMatchKind.DomainSuffix, domain, GuardAction.Direct, "Yandex fallback domain"));
        }

        // --- VK / Mail.ru / MAX / GameCenter ecosystem (DIRECT) ---
        rules.Add(new(
            "builtin:vk:path",
            "vk",
            GuardMatchKind.ProcessPathRegex,
            @"(?:AppData[\\/](?:Local|Roaming)(?:[\\/]Programs)?|Program Files(?: \(x86\))?|Applications|opt)[\\/](?:Mail\.Ru|VK(?:\s?Play|\s?Messenger|\s?Calls)?|GameCenter|Disk-O|MAX|ICQ|Amigo|Sputnik)(?:[\\/]|$)",
            GuardAction.Direct,
            "VK / Mail.ru / MAX / GameCenter paths"));
        rules.Add(new(
            "builtin:vk:name",
            "vk",
            GuardMatchKind.ProcessNameRegex,
            @"^(?:gamecenter|vkplayloader|atom|atom_update|vk|vkapp|vk-messenger|vkcalls|max|max-service|disk-o|mailruupdater|guardmailru|amigo|sputnik|icq)(?:\.exe)?$",
            GuardAction.Direct,
            "VK / Mail.ru / MAX / GameCenter process names"));
        rules.Add(new("builtin:vk:geosite-mailru-group", "vk", GuardMatchKind.Geosite, "mailru-group", GuardAction.Direct, "VK Group / Mail.ru geosite"));

        string[] vkFallbackDomains =
        [
            "vk.com",
            "vk.ru",
            "mail.ru",
            "vkplay.ru",
            "vkplay.live",
            "max.ru",
            "oneme.ru",
            "sferum.ru",
            "rustore.ru",
            "userapi.com",
            "mycdn.me",
            "dzen.ru",
            "ok.ru"
        ];
        foreach (var domain in vkFallbackDomains)
        {
            rules.Add(new($"builtin:vk:fb:{domain}", "vk", GuardMatchKind.DomainSuffix, domain, GuardAction.Direct, "VK fallback domain"));
        }

        // --- Direct DNS policies for isolated ecosystems ---
        dns.Add(new("geosite:yandex", GuardDnsTargets.DirectDnsSentinel));
        dns.Add(new("geosite:mailru-group", GuardDnsTargets.DirectDnsSentinel));

        // --- Publisher rules for Authenticode / codesign auto-detection ---
        var publishers = new List<GuardPublisherRule>
        {
            new("Yandex", GuardAction.Direct, "yandex"),
            new("VK Company", GuardAction.Direct, "vk"),
            new("VK LLC", GuardAction.Direct, "vk"),
            new("OOO VK", GuardAction.Direct, "vk"),
            new("Mail.Ru", GuardAction.Direct, "vk"),
            new("Communication Platform", GuardAction.Direct, "vk"),
            new("MY.GAMES", GuardAction.Direct, "vk")
        };

        return new GuardProviderContribution(rules, dns, publishers);
    }
}
