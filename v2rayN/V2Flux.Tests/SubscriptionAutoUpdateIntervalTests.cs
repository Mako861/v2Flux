using ServiceLib.Models.Entities;
using ServiceLib.V2Flux;

namespace V2Flux.Tests;

public class SubscriptionAutoUpdateIntervalTests
{
    [Test]
    public async Task UnsetIntervalAcceptsInitialAndUpdatedHeaderValues()
    {
        var item = new SubItem
        {
            Id = "sub-1",
            AutoUpdateInterval = 0,
            AutoUpdateIntervalUserSet = false
        };

        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, 360)).IsTrue();

        item.AutoUpdateInterval = 360;
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, 360)).IsFalse();
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, 720)).IsTrue();
    }

    [Test]
    public async Task UserSetOrDisabledIntervalIgnoresServerHeader()
    {
        var customItem = new SubItem
        {
            Id = "sub-2",
            AutoUpdateInterval = 180,
            AutoUpdateIntervalUserSet = true
        };
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(customItem, 720)).IsFalse();

        var disabledItem = new SubItem
        {
            Id = "sub-3",
            AutoUpdateInterval = 0,
            AutoUpdateIntervalUserSet = true
        };
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(disabledItem, 360)).IsFalse();
    }

    [Test]
    public async Task NonPositiveHeaderIntervalIsAlwaysIgnored()
    {
        var item = new SubItem
        {
            Id = "sub-4",
            AutoUpdateInterval = 0,
            AutoUpdateIntervalUserSet = false
        };
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, 0)).IsFalse();
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderAutoUpdateInterval(item, -60)).IsFalse();
    }

    [Test]
    public async Task ProfileTitleAppliesOnlyWhenNotUserSetAndReappliesAfterReset()
    {
        var item = new SubItem
        {
            Id = "sub-title-1",
            Remarks = "My sub",
            RemarksUserSet = false
        };

        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "Provider VPN")).IsTrue();
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "   ")).IsFalse();

        item.Remarks = "Provider VPN";
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "Provider VPN")).IsFalse();
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "Provider VPN v2")).IsTrue();

        item.RemarksUserSet = true;
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "Provider VPN v2")).IsFalse();

        // After reset, RemarksUserSet is false so header title applies again.
        item.RemarksUserSet = false;
        await Assert.That(SubscriptionHeaderParser.ShouldApplyHeaderProfileTitle(item, "Provider VPN v2")).IsTrue();
    }

    [Test]
    public async Task MultipleSubscriptionsWithEmptyOrIdenticalRemarksCoexistInSqlite()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"v2flux-sub-remarks-{Guid.NewGuid():N}.db");
        try
        {
            using var db = new SQLite.SQLiteConnection(dbPath);
            db.CreateTable<SubItem>();

            var items = new[]
            {
                new SubItem { Id = "a", Remarks = string.Empty, Url = "https://example.com/1", RemarksUserSet = false },
                new SubItem { Id = "b", Remarks = string.Empty, Url = "https://example.com/2", RemarksUserSet = false },
                new SubItem { Id = "c", Remarks = "SameName", Url = "https://example.com/3", RemarksUserSet = true },
                new SubItem { Id = "d", Remarks = "SameName", Url = "https://example.com/4", RemarksUserSet = true },
            };

            foreach (var sub in items)
            {
                db.Insert(sub);
            }

            var stored = db.Table<SubItem>().OrderBy(s => s.Id).ToList();
            await Assert.That(stored.Count).IsEqualTo(4);
            await Assert.That(stored[0].Remarks).IsEqualTo(string.Empty);
            await Assert.That(stored[1].Remarks).IsEqualTo(string.Empty);
            await Assert.That(stored[2].Remarks).IsEqualTo("SameName");
            await Assert.That(stored[3].Remarks).IsEqualTo("SameName");
        }
        finally
        {
            try
            {
                File.Delete(dbPath);
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }
    }
}
