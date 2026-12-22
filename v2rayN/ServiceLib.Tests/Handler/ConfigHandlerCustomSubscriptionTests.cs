using ServiceLib.Tests.CoreConfig;
using ServiceLib.V2Flux;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ConfigHandlerCustomSubscriptionTests
{
    private const string FullXrayConfigs = """
        [
          {"remarks":"custom-1","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}},
          {"remarks":"custom-2","inbounds":[{"tag":"socks","listen":"127.0.0.1","port":10808,"protocol":"socks","settings":{"auth":"noauth","udp":true}}],"outbounds":[{"tag":"proxy","protocol":"vless","settings":{"vnext":[{"address":"127.0.0.1","port":443,"users":[{"id":"00000000-0000-0000-0000-000000000001","encryption":"none"}]}]},"streamSettings":{"network":"tcp"}}],"routing":{"domainStrategy":"AsIs","rules":[]}}
        ]
        """;

    [Test]
    public async Task AddBatchServers_FullConfigsFromSubscription_InheritSubscriptionPreSocksPort()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
            PreSocksPort = 10808,
        });
        var oldProfile = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "old");
        oldProfile.Subid = subId;
        oldProfile.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(oldProfile);

        var count = await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await count.Should().BeEqualTo(2);
        await profiles.Should().HaveCount(2);
        await profiles.Any(profile => profile.IndexId == oldProfile.IndexId).Should().BeFalse();
        foreach (var profile in profiles)
        {
            await profile.ConfigType.Should().BeEqualTo(EConfigType.Custom);
            await profile.PreSocksPort.Should().BeEqualTo(10808);
        }
    }

    [Test]
    public async Task ManagedRefresh_PreservesSortWhenActiveProfileIdChanges()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var subId = Guid.NewGuid().ToString("N");
        var subscription = new SubItem
        {
            Id = subId,
            Remarks = "managed",
            CustomCoreType = ECoreType.Xray,
            PreSocksPort = -1,
        };
        await SQLiteHelper.Instance.InsertAsync(subscription);
        await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true);
        var initial = (await ConfigDbQuery.ProfileItems(subId))!;
        var first = initial.Single(p => p.Remarks == "custom-1");
        var active = initial.Single(p => p.Remarks == "custom-2");
        var manager = ProfileExManager.Instance;
        manager.SetSort(first.IndexId, 10);
        manager.SetSort(active.IndexId, 20);
        await manager.SaveTo();
        config.IndexId = active.IndexId;

        await (await ConfigDbHandler.AddBatchServers(FullXrayConfigs, subId, true)).Should().BeEqualTo(2);
        var refreshed = (await ConfigDbQuery.ProfileItems(subId))!;
        var replacement = refreshed.Single(p => p.Remarks == active.Remarks);
        await (replacement.IndexId != active.IndexId).Should().BeTrue();
        await config.IndexId.Should().BeEqualTo(replacement.IndexId);

        var reloaded = new ProfileExManager();
        await reloaded.Init();
        await reloaded.GetSort(first.IndexId).Should().BeEqualTo(10);
        await reloaded.GetSort(replacement.IndexId).Should().BeEqualTo(20);
    }

    [Test]
    public async Task ManagedRefresh_RenameDeleteAndAddPreserveUnambiguousOrder()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var subId = Guid.NewGuid().ToString("N");
        await SQLiteHelper.Instance.InsertAsync(new SubItem
        {
            Id = subId, Remarks = "managed", CustomCoreType = ECoreType.Xray, PreSocksPort = -1,
        });
        var oldData = FullXrayConfigs.Replace(
            "\"remarks\":\"custom-2\"", "\"remarks\":\"custom-2\",\"testIdentity\":2");
        await ConfigDbHandler.AddBatchServers(oldData, subId, true);
        var initial = (await ConfigDbQuery.ProfileItems(subId))!;
        var renamed = initial.Single(p => p.Remarks == "custom-1");
        var removed = initial.Single(p => p.Remarks == "custom-2");
        var manager = ProfileExManager.Instance;
        manager.SetSort(renamed.IndexId, 20);
        manager.SetSort(removed.IndexId, 10);
        await manager.SaveTo();
        config.IndexId = renamed.IndexId;
        var newData = oldData.Replace("custom-1", "renamed").Replace("custom-2", "added")
            .Replace("\"testIdentity\":2", "\"testIdentity\":3");

        await (await ConfigDbHandler.AddBatchServers(newData, subId, true)).Should().BeEqualTo(2);
        var refreshed = (await ConfigDbQuery.ProfileItems(subId))!;
        var replacement = refreshed.Single(p => p.Remarks == "renamed");
        var added = refreshed.Single(p => p.Remarks == "added");
        await (replacement.IndexId != renamed.IndexId).Should().BeTrue();
        await config.IndexId.Should().BeEqualTo(replacement.IndexId);
        await (added.IndexId != removed.IndexId).Should().BeTrue();
        var reloaded = new ProfileExManager();
        await reloaded.Init();
        await reloaded.GetSort(replacement.IndexId).Should().BeEqualTo(20);
        await (reloaded.GetSort(added.IndexId) > 20).Should().BeTrue();
    }

    [Test]
    public async Task ManagedRefresh_DuplicateNamesDoNotInheritAmbiguousIdsOrRanks()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();
        var subId = Guid.NewGuid().ToString("N");
        await SQLiteHelper.Instance.InsertAsync(new SubItem
        {
            Id = subId, Remarks = "managed", CustomCoreType = ECoreType.Xray, PreSocksPort = -1,
        });
        var duplicates = FullXrayConfigs.Replace("custom-2", "custom-1");
        await ConfigDbHandler.AddBatchServers(duplicates, subId, true);
        var initial = (await ConfigDbQuery.ProfileItems(subId))!;
        var manager = ProfileExManager.Instance;
        manager.SetSort(initial[0].IndexId, 10);
        manager.SetSort(initial[1].IndexId, 20);
        await manager.SaveTo();
        config.IndexId = initial[0].IndexId;

        await (await ConfigDbHandler.AddBatchServers(duplicates, subId, true)).Should().BeEqualTo(2);
        var refreshed = (await ConfigDbQuery.ProfileItems(subId))!;
        await refreshed.Any(p => initial.Any(old => old.IndexId == p.IndexId)).Should().BeFalse();
        var reloaded = new ProfileExManager();
        await reloaded.Init();
        foreach (var profile in refreshed)
        {
            await (reloaded.GetSort(profile.IndexId) > 20).Should().BeTrue();
        }
        await refreshed.Any(p => p.IndexId == config.IndexId).Should().BeTrue();
    }

    [Test]
    public async Task AddBatchServers_UnsuccessfulSubscriptionUpdate_PreservesExistingProfiles()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subId = $"sub-failed-{Guid.NewGuid():N}";
        await SQLiteHelper.Instance.ReplaceAsync(new SubItem
        {
            Id = subId,
            Remarks = "sub",
            Url = "http://127.0.0.1/sub",
        });

        var existing = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "existing");
        existing.Subid = subId;
        existing.IsSub = true;
        await SQLiteHelper.Instance.InsertAsync(existing);

        var invalidSubscription = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("not a valid profile"));
        var count = await ConfigDbHandler.AddBatchServers(invalidSubscription, subId, true);
        var profiles = await ConfigDbQuery.ProfileItems(subId) ?? [];

        await (count < 1).Should().BeTrue();
        await profiles.Should().HaveCount(1);
        await profiles[0].IndexId.Should().BeEqualTo(existing.IndexId);
    }

    [Test]
    public async Task AddBatchServers_InvalidManagedResponsePreservesExistingProfiles()
    {
        var config = CoreConfigTestFactory.CreateConfig();
        CoreConfigTestFactory.BindAppManagerConfig(config);
        TestDatabase.Initialize();

        var subscription = new SubItem
        {
            Id = $"sub-managed-{Guid.NewGuid():N}",
            Remarks = "managed",
            Url = "https://example.test/",
            CustomCoreType = ECoreType.Xray,
            PreSocksPort = V2FluxConstants.PreSocksSentinel,
        };
        var existing = CoreConfigTestFactory.CreateVmessNode(ECoreType.Xray, $"profile-{Guid.NewGuid():N}", "existing");
        existing.Subid = subscription.Id;
        existing.IsSub = true;
        var db = SQLiteHelper.Instance;
        try
        {
            await db.InsertAsync(subscription);
            await db.InsertAsync(existing);
            var invalid = FullXrayConfigs.TrimEnd().TrimEnd(']') + ",{}]";
            var count = await ConfigDbHandler.AddBatchServers(invalid, subscription.Id, true);
            var profiles = await ConfigDbQuery.ProfileItems(subscription.Id) ?? [];

            await (count < 1).Should().BeTrue();
            await profiles.Should().HaveCount(1);
            await profiles[0].IndexId.Should().BeEqualTo(existing.IndexId);
        }
        finally
        {
            await db.DeleteAsync(existing);
            await db.DeleteAsync(subscription);
        }
    }

}
