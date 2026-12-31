using ServiceLib.V2Flux;

namespace ServiceLib.Tests.Handler;

public class ManagedSubscriptionDownloadTests
{
    private const string Ordinary = """{"inbounds":[{"protocol":"tun"}],"outbounds":[{"protocol":"vless","tag":"proxy"},{"protocol":"freedom","tag":"direct"}],"routing":{"rules":[{"type":"field","ruleTag":"ordinary tag","domain":["domain:example.org"],"outboundTag":"direct"}]}}""";
    private const string Marked = """{"outbounds":[{"protocol":"vless"}],"routing":{"rules":[{"ruleTag":"USER_CUSTOM_RULES"}]}}""";
    private const string Regex = """{"outbounds":[{"protocol":"vless"}],"routing":{"rules":[{"process":["path-regexp:(?i).*App"],"outboundTag":"proxy"}]}}""";

    [Test]
    public async Task ForkMarkersPreservePayloadAndUseOneRequest()
    {
        foreach (var payload in new[] { Marked, Regex })
        {
            var agents = new List<string>();
            var result = await Fetch((url, agent) =>
            {
                agents.Add(agent);
                return Task.FromResult(payload);
            });
            await result.Content.Should().BeEqualTo(payload);
            await result.RequiresAdaptation.Should().BeFalse();
            await agents.Count.Should().BeEqualTo(1);
            await agents[0].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
        }
    }

    [Test]
    public async Task OrdinaryConfigUsesOneRequestAndNotifiesOnceAfterImport()
    {
        var agents = new List<string>();
        var result = await Fetch((url, agent) =>
        {
            agents.Add(agent);
            return Task.FromResult(Ordinary);
        });
        var messages = new List<string>();
        ManagedSubscriptionDownload.NotifyAdaptation(result.RequiresAdaptation, true, messages.Add);
        await result.Content.Should().BeEqualTo(Ordinary);
        await result.RequiresAdaptation.Should().BeTrue();
        await agents.Count.Should().BeEqualTo(1);
        await agents[0].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
        await messages.Count.Should().BeEqualTo(1);
        await messages[0].Should().Contain("адаптирована");
        messages.Clear();
        ManagedSubscriptionDownload.NotifyAdaptation(result.RequiresAdaptation, false, messages.Add);
        await messages.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task MixedOrdinaryAndForkConfigsArePreservedWithoutAnotherRequest()
    {
        var payload = $"[{Marked},{Ordinary}]";
        var agents = new List<string>();
        var result = await Fetch((url, agent) =>
        {
            agents.Add(agent);
            return Task.FromResult(payload);
        });
        await result.Content.Should().BeEqualTo(payload);
        await result.RequiresAdaptation.Should().BeTrue();
        await agents.Count.Should().BeEqualTo(1);
        await agents[0].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
    }

    [Test]
    public async Task IndependentUpdatesUseOnlyTheSelectedAgent()
    {
        var agents = new List<string>();
        Task<string> Download(string url, string agent) { agents.Add(agent); return Task.FromResult(Ordinary); }
        var one = await Fetch(Download);
        var two = await Fetch(Download);
        await one.RequiresAdaptation.Should().BeTrue();
        await two.RequiresAdaptation.Should().BeTrue();
        await agents.Count.Should().BeEqualTo(2);
        await agents[0].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
        await agents[1].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
    }

    [Test]
    public async Task InvalidManagedResponseDoesNotRetryWithAnotherAgent()
    {
        foreach (var payload in new[] { "", "   ", "{invalid", "[]", "[" + Ordinary + ",{}]" })
        {
            var agents = new List<string>();
            var failed = await Fetch((url, agent) =>
            {
                agents.Add(agent);
                return Task.FromResult(payload);
            });
            var messages = new List<string>();
            ManagedSubscriptionDownload.NotifyAdaptation(failed.RequiresAdaptation, false, messages.Add);
            await failed.Content.Should().BeEqualTo("");
            await failed.RequiresAdaptation.Should().BeFalse();
            await messages.Count.Should().BeEqualTo(0);
            await agents.Count.Should().BeEqualTo(1);
            await agents[0].Should().BeEqualTo(V2FluxConstants.UserAgentV2Flux);
        }
    }

    [Test]
    public async Task NormalSubscriptionKeepsItsAgent()
    {
        var item = new SubItem { UserAgent = "custom-agent" };
        await ManagedSubscriptionDownload.UserAgent(item).Should().BeEqualTo("custom-agent");
    }

    [Test]
    public async Task AdditionalDocumentsAreCombinedOnlyWhenAllAreValid()
    {
        var item = new SubItem { Url = "https://one.test", MoreUrl = "https://two.test" };
        var result = await ManagedSubscriptionDownload.DownloadAllAsync(item,
            (url, _) => Task.FromResult(url.Contains("one.test") ? Marked : Ordinary), default);
        await result.RequiresAdaptation.Should().BeTrue();
        await System.Text.Json.Nodes.JsonNode.Parse(result.Content)!.AsArray().Count.Should().BeEqualTo(2);
        var invalid = await ManagedSubscriptionDownload.DownloadAllAsync(item,
            (url, _) => Task.FromResult(url.Contains("one.test") ? Marked : "[]"), default);
        await invalid.Content.Should().BeEqualTo(string.Empty);
    }

    [Test]
    public async Task SplitUserMarkersDoNotTriggerAdaptation()
    {
        foreach (var marker in new[] { "USER_UP_RULES", "USER_DOWN_RULES" })
        {
            var payload = "{\"outbounds\":[{\"protocol\":\"vless\",\"tag\":\"proxy\"}],\"routing\":{\"rules\":[{\"type\":\"field\",\"ruleTag\":\"" + marker + "\",\"outboundTag\":\"proxy\"}]}}";
            var result = await Fetch((_, _) => Task.FromResult(payload));
            await result.Content.Should().BeEqualTo(payload);
            await result.RequiresAdaptation.Should().BeFalse();
        }
    }

    private static Task<ManagedSubscriptionDownload.Result> Fetch(Func<string, string, Task<string>> download)
    {
        var item = new SubItem { Url = "https://example.test/", PreSocksPort = V2FluxConstants.PreSocksSentinel };
        return ManagedSubscriptionDownload.DownloadAllAsync(item,
            (url, _) => download(url, ManagedSubscriptionDownload.UserAgent(item)), default);
    }
}
