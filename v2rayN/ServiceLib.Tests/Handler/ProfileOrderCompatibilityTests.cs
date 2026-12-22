using ServiceLib.V2Flux;

namespace ServiceLib.Tests.Handler;

[NotInParallel]
public class ProfileOrderCompatibilityTests
{
    [Test]
    public async Task SortByGroupNameUsesRemarksInsteadOfId()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var alpha = new SubItem { Id = prefix + "z", Remarks = "Alpha" };
        var zulu = new SubItem { Id = prefix + "a", Remarks = "Zulu" };
        var first = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = alpha.Id };
        var second = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = zulu.Id };
        var previousConfig = ConfigState.Instance.Current;
        try
        {
            ConfigState.Instance.SetCurrent(new Config { GuiItem = new GUIItem() });
            await db.InsertAsync(alpha);
            await db.InsertAsync(zulu);
            await db.InsertAsync(first);
            await db.InsertAsync(second);
            var rows = (await ConfigDbQuery.ProfileModels("", ""))!
                .Where(row => row.Subid == alpha.Id || row.Subid == zulu.Id).ToList();
            var ascending = await ConfigDbHandler.SortProfilesAsync(rows, EServerColName.SubRemarks, true);
            var descending = await ConfigDbHandler.SortProfilesAsync(rows, EServerColName.SubRemarks, false);
            await (ascending.First().IndexId == first.IndexId).Should().BeTrue();
            await (descending.First().IndexId == second.IndexId).Should().BeTrue();
        }
        finally
        {
            await db.DeleteAsync(first);
            await db.DeleteAsync(second);
            await db.DeleteAsync(alpha);
            await db.DeleteAsync(zulu);
            ConfigState.Instance.SetCurrent(previousConfig);
        }
    }

    [Test]
    public async Task ScheduledAttemptCannotOverwriteEditsOrRestoreDeletedGroup()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        var item = new SubItem { Id = Guid.NewGuid().ToString("N"), Url = "https://first.test" };
        try
        {
            await db.InsertAsync(item);
            await SubscriptionSnapshot.RecordAttemptAsync(item, 100);
            await SubscriptionSnapshot.RecordAttemptAsync(item, 50);
            var changed = (await ConfigDbQuery.GetSubItem(item.Id))!;
            await (changed.UpdateTime == 100L).Should().BeTrue();
            changed.Url = "https://second.test";
            await db.UpdateAsync(changed);
            await SubscriptionSnapshot.RecordAttemptAsync(item, 200);
            var saved = (await ConfigDbQuery.GetSubItem(item.Id))!;
            await (saved.Url == changed.Url).Should().BeTrue();
            await (saved.UpdateTime == 100L).Should().BeTrue();
            await db.DeleteAsync(item);
            await SubscriptionSnapshot.RecordAttemptAsync(item, 300);
            await (await ConfigDbQuery.GetSubItem(item.Id) == null).Should().BeTrue();
        }
        finally
        {
            await db.DeleteAsync(item);
        }
    }

    [Test]
    public async Task RemoveServersTreatsQuotedSubidAsData()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var quoted = prefix + "'group";
        var subscribed = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = quoted, IsSub = true };
        var manual = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = quoted, IsSub = false };
        var other = new ProfileItem { IndexId = Guid.NewGuid().ToString("N"), Subid = prefix, IsSub = true };
        try
        {
            await db.InsertAsync(subscribed);
            await db.InsertAsync(manual);
            await db.InsertAsync(other);
            await ConfigDbHandler.RemoveServersViaSubid(quoted, true);
            await (await ConfigDbQuery.GetProfileItem(subscribed.IndexId) == null).Should().BeTrue();
            await (await ConfigDbQuery.GetProfileItem(manual.IndexId) != null).Should().BeTrue();
            await (await ConfigDbQuery.GetProfileItem(other.IndexId) != null).Should().BeTrue();
            await ConfigDbHandler.RemoveServersViaSubid(quoted, false);
            await (await ConfigDbQuery.GetProfileItem(manual.IndexId) == null).Should().BeTrue();
            await (await ConfigDbQuery.GetProfileItem(other.IndexId) != null).Should().BeTrue();
        }
        finally
        {
            await db.DeleteAsync(subscribed);
            await db.DeleteAsync(manual);
            await db.DeleteAsync(other);
        }
    }

    [Test]
    public async Task ProfileModelsFiltersByGroupAndPreservesInsertionOrder()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var subA = new SubItem { Id = prefix + "-a", Remarks = "GroupA" };
        var subB = new SubItem { Id = prefix + "-b", Remarks = "GroupB" };
        var first = new ProfileItem { IndexId = prefix + "-1", Subid = subA.Id, Remarks = "Node'One", Address = "10.0.0.1" };
        var second = new ProfileItem { IndexId = prefix + "-2", Subid = subA.Id, Remarks = "Node'Two", Address = "10.0.0.2" };
        var otherGroup = new ProfileItem { IndexId = prefix + "-3", Subid = subB.Id, Remarks = "Node'Three", Address = "10.0.0.3" };
        try
        {
            await db.InsertAsync(subA);
            await db.InsertAsync(subB);
            await db.InsertAsync(first);
            await db.InsertAsync(second);
            await db.InsertAsync(otherGroup);

            var filtered = await ConfigDbQuery.ProfileModels(subA.Id, "Node'");
            await (filtered != null && filtered.Count == 2).Should().BeTrue();
            await (filtered![0].IndexId == first.IndexId).Should().BeTrue();
            await (filtered[1].IndexId == second.IndexId).Should().BeTrue();
        }
        finally
        {
            await db.DeleteAsync(first);
            await db.DeleteAsync(second);
            await db.DeleteAsync(otherGroup);
            await db.DeleteAsync(subA);
            await db.DeleteAsync(subB);
        }
    }

    [Test]
    public async Task UpdateProcessWithCanceledTokenStopsBeforeMutation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new SubscriptionHandler(new Config { GuiItem = new GUIItem() }, false, (_, _) => Task.CompletedTask);
        var result = await handler.UpdateProcess(["nonexistent-sub"], cts.Token);
        await result.Should().BeFalse();
    }

    [Test]
    public async Task MigrateV2FluxManagedFlagIsIdempotentAndPreservesNormalPorts()
    {
        TestDatabase.Initialize();
        var db = SQLiteHelper.Instance;
        var prefix = Guid.NewGuid().ToString("N");
        var legacySub = new SubItem { Id = prefix + "-sub-legacy", PreSocksPort = V2FluxConstants.PreSocksSentinel, IsV2FluxManaged = false };
        var normalSub = new SubItem { Id = prefix + "-sub-normal", PreSocksPort = 10808, IsV2FluxManaged = false };
        var legacyProfile = new ProfileItem { IndexId = prefix + "-prof-legacy", Subid = legacySub.Id, PreSocksPort = V2FluxConstants.PreSocksSentinel, IsV2FluxManaged = false };
        var normalProfile = new ProfileItem { IndexId = prefix + "-prof-normal", Subid = normalSub.Id, PreSocksPort = 10808, IsV2FluxManaged = false };
        try
        {
            await db.InsertAsync(legacySub);
            await db.InsertAsync(normalSub);
            await db.InsertAsync(legacyProfile);
            await db.InsertAsync(normalProfile);

            db.MigrateV2FluxManagedFlag();
            db.MigrateV2FluxManagedFlag();

            var migratedSub = (await ConfigDbQuery.GetSubItem(legacySub.Id))!;
            var keptSub = (await ConfigDbQuery.GetSubItem(normalSub.Id))!;
            var migratedProfile = (await ConfigDbQuery.GetProfileItem(legacyProfile.IndexId))!;
            var keptProfile = (await ConfigDbQuery.GetProfileItem(normalProfile.IndexId))!;

            await migratedSub.IsV2FluxManaged.Should().BeTrue();
            await migratedSub.PreSocksPort.Should().BeNull();
            await ManagedProfilePolicy.IsManagedSubscription(migratedSub).Should().BeTrue();

            await keptSub.IsV2FluxManaged.Should().BeFalse();
            await (keptSub.PreSocksPort == 10808).Should().BeTrue();
            await ManagedProfilePolicy.IsManagedSubscription(keptSub).Should().BeFalse();

            await migratedProfile.IsV2FluxManaged.Should().BeTrue();
            await migratedProfile.PreSocksPort.Should().BeNull();
            await ManagedProfilePolicy.IsManagedProfile(migratedProfile).Should().BeTrue();

            await keptProfile.IsV2FluxManaged.Should().BeFalse();
            await (keptProfile.PreSocksPort == 10808).Should().BeTrue();
            await ManagedProfilePolicy.IsManagedProfile(keptProfile).Should().BeFalse();
        }
        finally
        {
            await db.DeleteAsync(legacyProfile);
            await db.DeleteAsync(normalProfile);
            await db.DeleteAsync(legacySub);
            await db.DeleteAsync(normalSub);
        }
    }
}
