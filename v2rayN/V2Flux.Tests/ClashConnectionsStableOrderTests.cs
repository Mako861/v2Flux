using System.Collections.Specialized;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.ViewModels;

namespace V2Flux.Tests;

[NotInParallel("ClashConnectionsStableOrder")]
public class ClashConnectionsStableOrderTests
{
    private static ConnectionItem Conn(string id, string host, ulong download = 100, ulong upload = 50, DateTime? start = null) => new()
    {
        id = id,
        download = download,
        upload = upload,
        start = start ?? DateTime.UtcNow.AddSeconds(-5),
        chains = ["DIRECT"],
        rule = "Match",
        rulePayload = "",
        metadata = new MetadataItem
        {
            host = host,
            network = "tcp",
            type = "HTTP",
            sourceIP = "127.0.0.1",
            sourcePort = "50000",
            destinationIP = "203.0.113.1",
            destinationPort = "443"
        }
    };

    [Test]
    public async Task StableOrderUpdatesInPlaceAppendsNewAndPinsClosedWithoutReset()
    {
        var orig = ConfigTextHandler.Config.ClashUIItem?.ConnectionsStableOrder ?? false;
        ConfigTextHandler.Config.ClashUIItem ??= new ClashUIItem();
        ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = true;
        try
        {
            var vm = new ClashConnectionsViewModel();
            var resetCount = 0;
            vm.ConnectionItems.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    resetCount++;
                }
            };

            await vm.RefreshConnections([Conn("c1", "one.test", 100), Conn("c2", "two.test", 200)]);
            var ref1 = vm.ConnectionItems[0];
            var ref2 = vm.ConnectionItems[1];
            vm.SelectedSource = ref1;

            // Reorder live connections + add a brand new one + close c2.
            await vm.RefreshConnections([Conn("c3", "three.test", 300), Conn("c1", "one.test", 1024)]);

            await Assert.That(resetCount).IsEqualTo(0);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(3);
            await Assert.That(ReferenceEquals(vm.ConnectionItems[0], ref1)).IsTrue();
            await Assert.That(ReferenceEquals(vm.ConnectionItems[1], ref2)).IsTrue();
            await Assert.That(vm.ConnectionItems[0].Download).IsEqualTo(1024UL);
            await Assert.That(vm.ConnectionItems[0].IsClosed).IsFalse();
            await Assert.That(vm.ConnectionItems[1].IsClosed).IsTrue();
            await Assert.That(vm.ConnectionItems[1].UploadSpeed).IsEqualTo("0 B/s");
            await Assert.That(vm.ConnectionItems[2].Id).IsEqualTo("c3");
            await Assert.That(ReferenceEquals(vm.SelectedSource, ref1)).IsTrue();

            // Turning StableOrder off immediately prunes closed rows.
            vm.StableOrder = false;
            await Task.Delay(30);
            await vm.RefreshConnections([Conn("c3", "three.test", 300), Conn("c1", "one.test", 1024)]);
            await Assert.That(vm.ConnectionItems.Any(x => x.Id == "c2")).IsFalse();
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(2);
        }
        finally
        {
            ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = orig;
        }
    }

    [Test]
    public async Task StableOrderPrunesClosedRowsAfterRetentionWindowButProtectsSelected()
    {
        var orig = ConfigTextHandler.Config.ClashUIItem?.ConnectionsStableOrder ?? false;
        ConfigTextHandler.Config.ClashUIItem ??= new ClashUIItem();
        ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = true;
        try
        {
            var vm = new ClashConnectionsViewModel();
            var t0 = new DateTimeOffset(2026, 12, 27, 16, 0, 0, TimeSpan.Zero);

            await vm.RefreshConnections([Conn("c1", "keep.test"), Conn("c2", "drop.test"), Conn("c3", "sel.test")], t0);
            vm.SelectedSource = vm.ConnectionItems.First(x => x.Id == "c3");

            // Both c2 and c3 close at t0 + 2s.
            var tClosed = t0.AddSeconds(2);
            await vm.RefreshConnections([Conn("c1", "keep.test")], tClosed);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(3);

            // Within retention window (tClosed + 10s), both remain visible.
            await vm.RefreshConnections([Conn("c1", "keep.test")], tClosed.AddSeconds(10));
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(3);

            // After retention window (tClosed + 31s), unselected c2 is pruned while selected c3 stays.
            await vm.RefreshConnections([Conn("c1", "keep.test")], tClosed + ClashConnectionsViewModel.ClosedRowRetention + TimeSpan.FromSeconds(1));
            await Assert.That(vm.ConnectionItems.Any(x => x.Id == "c2")).IsFalse();
            await Assert.That(vm.ConnectionItems.Any(x => x.Id == "c3")).IsTrue();
        }
        finally
        {
            ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = orig;
        }
    }

    [Test]
    public async Task ClosedTabArchivesNewestFirstAndCapsRingBufferAt5000()
    {
        var orig = ConfigTextHandler.Config.ClashUIItem?.ConnectionsStableOrder ?? false;
        ConfigTextHandler.Config.ClashUIItem ??= new ClashUIItem();
        ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = false;
        try
        {
            var vm = new ClashConnectionsViewModel();
            var t0 = DateTime.UtcNow;

            // Populate 5002 active connections with monotonic start times.
            var batch1 = new List<ConnectionItem>(5002);
            for (var i = 1; i <= 5002; i++)
            {
                batch1.Add(Conn($"a{i}", $"host{i}.test", start: t0.AddMilliseconds(i)));
            }
            await vm.RefreshConnections(batch1);
            await Assert.That(vm.ActiveCount).IsEqualTo(ClashConnectionsViewModel.MaxRingBufferRows);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(ClashConnectionsViewModel.MaxRingBufferRows);
            // Newest connection is first; oldest (a1, a2) dropped from bottom.
            await Assert.That(vm.ConnectionItems[0].Id).IsEqualTo("a5002");
            await Assert.That(vm.ConnectionItems[^1].Id).IsEqualTo("a3");

            // Drop all active connections -> they move into Closed ring buffer capped at 5000.
            await vm.RefreshConnections([]);
            await Assert.That(vm.ActiveCount).IsEqualTo(0);
            await Assert.That(vm.ClosedCount).IsEqualTo(ClashConnectionsViewModel.MaxRingBufferRows);

            vm.ShowClosed = true;
            await vm.RefreshConnections([]);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(ClashConnectionsViewModel.MaxRingBufferRows);
            await Assert.That(vm.ConnectionItems[0].IsClosed).IsTrue();

            ((System.Windows.Input.ICommand)vm.ClearClosedCmd).Execute(null);
            await Assert.That(vm.ClosedCount).IsEqualTo(0);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(0);
        }
        finally
        {
            ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = orig;
        }
    }

    [Test]
    public async Task StableOrderKeepsClosedTabRowsPinnedAndAppendsNewlyClosedWithoutReset()
    {
        var orig = ConfigTextHandler.Config.ClashUIItem?.ConnectionsStableOrder ?? false;
        ConfigTextHandler.Config.ClashUIItem ??= new ClashUIItem();
        ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = true;
        try
        {
            var vm = new ClashConnectionsViewModel();
            var t0 = DateTimeOffset.UtcNow;

            await vm.RefreshConnections([Conn("c1", "one.test"), Conn("c2", "two.test"), Conn("c3", "three.test")], t0);
            await vm.RefreshConnections([Conn("c3", "three.test")], t0.AddSeconds(1));

            vm.ShowClosed = true;
            await vm.RefreshConnections([Conn("c3", "three.test")], t0.AddSeconds(2));
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(2);

            var ref0 = vm.ConnectionItems[0];
            var ref1 = vm.ConnectionItems[1];
            vm.SelectedSource = ref0;

            var resetCount = 0;
            vm.ConnectionItems.CollectionChanged += (_, e) =>
            {
                if (e.Action == NotifyCollectionChangedAction.Reset)
                {
                    resetCount++;
                }
            };

            // Closing c3 must append it to the bottom without resetting or moving existing rows.
            await vm.RefreshConnections([], t0.AddSeconds(3));
            await Assert.That(resetCount).IsEqualTo(0);
            await Assert.That(vm.ConnectionItems.Count).IsEqualTo(3);
            await Assert.That(ReferenceEquals(vm.ConnectionItems[0], ref0)).IsTrue();
            await Assert.That(ReferenceEquals(vm.ConnectionItems[1], ref1)).IsTrue();
            await Assert.That(vm.ConnectionItems[2].Id).IsEqualTo("c3");
            await Assert.That(ReferenceEquals(vm.SelectedSource, ref0)).IsTrue();

            // Turning StableOrder off on Closed immediately re-orders newest-first (c3 at index 0).
            vm.StableOrder = false;
            await Task.Delay(30);
            await Assert.That(vm.ConnectionItems[0].Id).IsEqualTo("c3");
        }
        finally
        {
            ConfigTextHandler.Config.ClashUIItem.ConnectionsStableOrder = orig;
        }
    }
}
