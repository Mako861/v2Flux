using System.Globalization;
using V2Flux.Core;

namespace V2Flux.Tests;

public class UserRulesDocumentTests
{
    private const string Proxy = "→ Xray";

    [Test]
    public async Task ParseAndSerializeRoundTripKeepsCommentsDisabledAndInvalidLines()
    {
        const string text = """
            # мои правила
            DOMAIN-SUFFIX,example.com,DIRECT
            # off: PROCESS-NAME,game.exe,PROXY
            IP-CIDR,10.0.0.0/8,DIRECT,no-resolve
            this is not a rule
            """;

        var entries = UserRulesDocument.Parse(text, Proxy);
        await Assert.That(entries.Count).IsEqualTo(5);
        await Assert.That(entries[0].Kind).IsEqualTo(UserRuleEntryKind.Comment);
        await Assert.That(entries[1].Kind).IsEqualTo(UserRuleEntryKind.Rule);
        await Assert.That(entries[2].Kind).IsEqualTo(UserRuleEntryKind.DisabledRule);
        await Assert.That(entries[2].Rule!.Enabled).IsFalse();
        await Assert.That(entries[3].Rule!.Flags).Contains("no-resolve");
        await Assert.That(entries[4].Kind).IsEqualTo(UserRuleEntryKind.Invalid);

        var serialized = UserRulesDocument.Serialize(entries);
        var reparsed = UserRulesDocument.Parse(serialized, Proxy);
        await Assert.That(reparsed.Count(x => x.Kind == UserRuleEntryKind.Rule)).IsEqualTo(2);
        await Assert.That(reparsed.Count(x => x.Kind == UserRuleEntryKind.DisabledRule)).IsEqualTo(1);
        await Assert.That(reparsed.Count(x => x.Kind == UserRuleEntryKind.Invalid)).IsEqualTo(1);
        await Assert.That(serialized).Contains("# мои правила");
        await Assert.That(serialized).Contains("# off: PROCESS-NAME,game.exe,PROXY");
    }

    [Test]
    public async Task DisabledRuleSurvivesToggleAndReload()
    {
        var entries = UserRulesDocument.Parse("DOMAIN-SUFFIX,example.com,PROXY", Proxy).ToList();
        var entry = entries.Single();
        entry.Kind = UserRuleEntryKind.DisabledRule;

        var serialized = UserRulesDocument.Serialize(entries);
        await Assert.That(serialized.Trim()).IsEqualTo("# off: DOMAIN-SUFFIX,example.com,PROXY");

        var reparsed = UserRulesDocument.Parse(serialized, Proxy);
        await Assert.That(reparsed.Single().Kind).IsEqualTo(UserRuleEntryKind.DisabledRule);
        await Assert.That(reparsed.Single().Rule!.Enabled).IsFalse();
    }

    [Test]
    [Arguments("IP-CIDR,1.2.3.4,DIRECT", "маску", "prefix length")]
    [Arguments("IP-CIDR,1.2.3.0/33,DIRECT", "маска", "prefix length")]
    [Arguments("IP-CIDR6,2001:db8::/129,DIRECT", "маска", "prefix length")]
    [Arguments("DST-PORT,9000-8000,DIRECT", "диапазона", "range")]
    [Arguments("NETWORK,icmp,DIRECT", "tcp", "tcp")]
    [Arguments("DOMAIN-SUFFIX,https://example.com,DIRECT", "схему", "scheme")]
    [Arguments("DOMAIN-REGEX,(unclosed,DIRECT", "скобки", "parentheses")]
    [Arguments(@"DOMAIN-REGEX,example\q,DIRECT", "неверный синтаксис", "invalid regex syntax")]
    [Arguments("PROCESS-NAME-REGEX,[z-a],DIRECT", "неверный синтаксис", "invalid regex syntax")]
    [Arguments("PROCESS-PATH-REGEX,/opt/game/**,DIRECT", "неверный синтаксис", "invalid regex syntax")]
    [Arguments(@"PROCESS-NAME-REGEX,F:\SteamLibrary\MechaBREAK,PROXY", "PROCESS-PATH или PROCESS-PATH-WILDCARD", "PROCESS-PATH or PROCESS-PATH-WILDCARD")]
    [Arguments("PROCESS-NAME-REGEX,C:/Games/app.exe,PROXY", "PROCESS-PATH или PROCESS-PATH-WILDCARD", "PROCESS-PATH or PROCESS-PATH-WILDCARD")]
    [Arguments("PROCESS-NAME-REGEX,/opt/game/app,PROXY", "PROCESS-PATH или PROCESS-PATH-WILDCARD", "PROCESS-PATH or PROCESS-PATH-WILDCARD")]
    [Arguments("UNKNOWN-TYPE,value,DIRECT", "неизвестный тип", "unknown rule type")]
    public async Task ValidationRejectsBrokenRules(string line, string russian, string english)
    {
        var original = CultureInfo.CurrentUICulture;
        try
        {
            foreach (var (language, expected) in new[] { ("ru", russian), ("en", english) })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
                var entry = UserRulesDocument.Parse(line, Proxy).Single();
                await Assert.That(entry.Error).IsNotNull();
                await Assert.That(entry.Error!).Contains(expected);
            }
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Test]
    [Arguments("IP-CIDR,10.0.0.0/8,DIRECT")]
    [Arguments("IP-CIDR6,2001:db8::/32,PROXY")]
    [Arguments("DOMAIN-SUFFIX,example.com,REJECT")]
    [Arguments("DST-PORT,443-8443,DIRECT")]
    [Arguments("NETWORK,udp,DIRECT")]
    [Arguments("PROCESS-PATH,C:\\Games\\app.exe,DIRECT")]
    [Arguments(@"PROCESS-PATH-REGEX,C:\Program Files (x86)\MechaBREAK.exe,PROXY")]
    [Arguments(@"PROCESS-PATH-REGEX,C:\Games\App[2]\app.exe,PROXY")]
    [Arguments(@"PROCESS-PATH-REGEX,^C:\\Games\\.*\.exe$,PROXY")]
    [Arguments("PROCESS-NAME-REGEX,^game.*,PROXY")]
    [Arguments(@"DOMAIN-REGEX,^example\.com$,DIRECT")]
    [Arguments("DOMAIN-REGEX,^a{1,2}$,DIRECT")]
    [Arguments("PROCESS-NAME-REGEX,^x,no-resolve$,PROXY")]
    public async Task ValidationAcceptsValidRules(string line)
    {
        var entries = UserRulesDocument.Parse(line, Proxy);
        await Assert.That(entries.Single().Kind).IsEqualTo(UserRuleEntryKind.Rule);
        await Assert.That(entries.Single().Error).IsNull();
    }

    [Test]
    public async Task ControlCharactersAndCommentsCannotInjectLines()
    {
        const string text = "DOMAIN-SUFFIX,example.com,DIRECT\r\n# comment with\r\ninjection";
        var entries = UserRulesDocument.Parse(text, Proxy);
        var serialized = UserRulesDocument.Serialize(entries);
        await Assert.That(serialized.Contains('\r')).IsFalse();
        await Assert.That(serialized).DoesNotContain("comment withinjection");

        var comment = UserRulesDocument.Parse("# a\r\nb", Proxy);
        await Assert.That(comment.Count).IsEqualTo(2);
        await Assert.That(comment[0].Kind).IsEqualTo(UserRuleEntryKind.Comment);
        await Assert.That(comment[1].Kind).IsEqualTo(UserRuleEntryKind.Invalid);
        var result = UserRulesDocument.Serialize(comment);
        await Assert.That(result.Contains('\r')).IsFalse();
    }

    [Test]
    public async Task PolicyNamesAreNormalized()
    {
        var entries = UserRulesDocument.Parse("""
            DOMAIN,example.com,→ Xray
            DOMAIN,blocked.example,BLOCK
            DOMAIN,x.example,PROXY
            """, Proxy);

        await Assert.That(entries[0].Rule!.Policy).IsEqualTo("PROXY");
        await Assert.That(entries[1].Rule!.Policy).IsEqualTo("REJECT");
        var serialized = UserRulesDocument.Serialize(entries);
        await Assert.That(serialized).Contains("DOMAIN,blocked.example,REJECT");
        await Assert.That(serialized).Contains("DOMAIN,example.com,PROXY");
        await Assert.That(serialized).DoesNotContain(Proxy);
        var runtime = UserRuleTextParser.Parse(serialized, MihomoConfigGenerator.ProxyName);
        await Assert.That(runtime[0].Policy).IsEqualTo(Proxy);
        await Assert.That(runtime[1].Policy).IsEqualTo("REJECT");
        await Assert.That(runtime[2].Policy).IsEqualTo(Proxy);

        // The serializer also handles rules supplied as objects by callers,
        // even if the policy was previously stored with the runtime alias.
        var imported = new UserRuleEntry
        {
            Kind = UserRuleEntryKind.DisabledRule,
            Rule = new UserRule("DOMAIN", "disabled.example", "xray", Enabled: false)
        };
        await Assert.That(UserRulesDocument.Serialize([imported])).Contains("DOMAIN,disabled.example,PROXY");
    }

    [Test]
    public async Task EmptyRuleValueUsesValueSpecificError()
    {
        var entry = UserRulesDocument.Parse("DOMAIN,,DIRECT", Proxy).Single();
        await Assert.That(entry.Kind).IsEqualTo(UserRuleEntryKind.Invalid);
        await Assert.That(entry.Error).Contains("value");
    }
}
