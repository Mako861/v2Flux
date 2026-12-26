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
}
