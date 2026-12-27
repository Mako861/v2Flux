using ServiceLib.Models.Dto;
using ServiceLib.V2Flux;
using V2Flux.Core;

namespace V2Flux.Tests;

public class WaveCRulesAndMonitoringTests
{
    [Test]
    public async Task BuildAppRuleByNameExtractsFileNameAndNormalizesPolicy()
    {
        var winRule = PickedPathRuleBuilder.BuildAppRule(@"C:\Program Files\App\app.exe", PickedPathRuleBuilder.MatchByName, "proxy");
        await Assert.That(winRule.Type).IsEqualTo("PROCESS-NAME");
        await Assert.That(winRule.Value).IsEqualTo("app.exe");
        await Assert.That(winRule.Policy).IsEqualTo("PROXY");

        var linuxRule = PickedPathRuleBuilder.BuildAppRule("/usr/bin/curl", PickedPathRuleBuilder.MatchByName, "UNKNOWN");
        await Assert.That(linuxRule.Type).IsEqualTo("PROCESS-NAME");
        await Assert.That(linuxRule.Value).IsEqualTo("curl");
        await Assert.That(linuxRule.Policy).IsEqualTo("DIRECT");
    }

    [Test]
    public async Task BuildAppRuleByPathNormalizesWindowsSeparators()
    {
        var rule = PickedPathRuleBuilder.BuildAppRule(@"C:/Games//Steam/steam.exe", PickedPathRuleBuilder.MatchByPath, "DIRECT");
        await Assert.That(rule.Type).IsEqualTo("PROCESS-PATH");
        await Assert.That(rule.Value).IsEqualTo(@"C:\Games\Steam\steam.exe");
        await Assert.That(PickedPathRuleBuilder.ToLine(rule)).IsEqualTo(@"PROCESS-PATH,C:\Games\Steam\steam.exe,DIRECT");
        await Assert.That(UserRulesDocument.Validate(rule)).IsNull();
    }

    [Test]
    public async Task BuildFolderRuleAppendsWildcardAndValidates()
    {
        var cases = new (string Input, string Expected)[]
        {
            (@"C:\Games\Steam", @"C:\Games\Steam\*"),
            (@"C:\Games\Steam\", @"C:\Games\Steam\*"),
            (@"C:\", @"C:\*"),
            ("/opt/tools/", "/opt/tools/*"),
            ("/opt/tools", "/opt/tools/*"),
        };

        foreach (var (input, expected) in cases)
        {
            var rule = PickedPathRuleBuilder.BuildFolderRule(input, "DIRECT");
            await Assert.That(rule.Type).IsEqualTo("PROCESS-PATH-WILDCARD");
            await Assert.That(rule.Value).IsEqualTo(expected);
            await Assert.That(UserRulesDocument.Validate(rule)).IsNull();
        }
    }

    [Test]
    public async Task BuildFolderRuleRejectsEmptyFolder()
    {
        var rule = PickedPathRuleBuilder.BuildFolderRule("", "DIRECT");
        await Assert.That(UserRulesDocument.Validate(rule)).IsNotNull();
    }

    [Test]
    public async Task ConnectionProcessMatcherSelectsByFullPathWhenAvailable()
    {
        var connections = new List<ConnectionItem>
        {
            new() { id = "1", metadata = new MetadataItem { process = "app.exe", processPath = @"C:\Apps\A\app.exe" } },
            new() { id = "2", metadata = new MetadataItem { process = "app.exe", processPath = @"c:\apps\a\app.exe" } },
            new() { id = "3", metadata = new MetadataItem { process = "app.exe", processPath = @"C:\Apps\B\app.exe" } },
            new() { id = "", metadata = new MetadataItem { process = "app.exe", processPath = @"C:\Apps\A\app.exe" } },
        };

        var ids = ConnectionProcessMatcher.SelectIds(connections, "app.exe", @"C:\Apps\A\app.exe");
        await Assert.That(ids.Count).IsEqualTo(2);
        await Assert.That(ids[0]).IsEqualTo("1");
        await Assert.That(ids[1]).IsEqualTo("2");
    }

    [Test]
    public async Task ConnectionProcessMatcherFallsBackToProcessNameWhenPathMissing()
    {
        var connections = new List<ConnectionItem>
        {
            new() { id = "a", metadata = new MetadataItem { process = "curl", processPath = "" } },
            new() { id = "b", metadata = new MetadataItem { process = "", processPath = "/usr/bin/curl" } },
            new() { id = "c", metadata = new MetadataItem { process = "firefox", processPath = "/usr/bin/firefox" } },
            new() { id = null, metadata = new MetadataItem { process = "curl" } },
        };

        var ids = ConnectionProcessMatcher.SelectIds(connections, "CURL", null);
        await Assert.That(ids.Count).IsEqualTo(2);
        await Assert.That(ids[0]).IsEqualTo("a");
        await Assert.That(ids[1]).IsEqualTo("b");
    }
}
