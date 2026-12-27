using System.Collections.Specialized;
using ServiceLib.Handler.Data;
using ServiceLib.Models.Configs;
using ServiceLib.Models.Dto;
using ServiceLib.ViewModels;

namespace V2Flux.Tests;

public class ClashConnectionsStableOrderTests
{
    private static ConnectionItem Conn(string id, string host, ulong download = 100, ulong upload = 50) => new()
    {
        id = id,
        download = download,
        upload = upload,
        start = DateTime.UtcNow.AddSeconds(-5),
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
}
