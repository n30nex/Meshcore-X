using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class NetworkExplorerTests
{
    private static ContactRecord Relay(byte id, byte second = 1) => new()
    {
        RadioId = "r", PublicKey = [id, second, .. new byte[30]], Name = $"Relay {id}",
        Type = (int)ContactType.Repeater, Latitude = 46, Longitude = -78
    };

    private static RxLogRecord Frame(long at, string hash, params byte[] path) => new()
    {
        RadioId = "r", ReceivedAt = at, PacketHash = hash, RouteType = (int)RouteType.Flood,
        PathLength = PathEncoding.Encode(1, path.Length), PathNodes = path, PayloadType = (int)PayloadType.GroupText
    };

    [Fact]
    public async Task KnownCopiesShareOnlyTheirIntersectionAndMatchWithinNinetySeconds()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        foreach (byte n in new byte[] { 1, 2, 3 }) db.UpsertContact(Relay(n));
        db.SaveRxLog(Frame(1000, "abc", 1, 2));
        db.SaveRxLog(Frame(2000, "abc", 1, 2));
        db.SaveRxLog(Frame(3000, "ABC", 3, 2));
        db.SaveRxLog(Frame(92_000, "abc", 1));
        var otherPayload = Frame(92_002, "abc", 3);
        otherPayload.PayloadType = (int)PayloadType.Ack;
        db.SaveRxLog(otherPayload);
        var otherRadio = Frame(4000, "abc", 1, 3);
        otherRadio.RadioId = "other";
        db.SaveRxLog(otherRadio);
        var data = NetworkExplorer.Build(db, "r", new(1000, 93_000));
        Assert.Equal(5, data.Receptions);
        Assert.Equal(3, data.ResolvedGroups);
        Assert.Equal(1, data.AlternativeGroups);
        Assert.All(data.Stations.Values, station => Assert.Equal(1, station.SharedBy));
        var path = Assert.Single(data.Routes, p => p.Receptions == 2);
        var peer = Assert.Single(path.Alternatives);
        Assert.Equal(1, peer.Value);
        Assert.Equal("Relay 3", peer.Key.Hops[0].Name);
        Assert.Same(path, Assert.Single(peer.Key.Alternatives).Key);
        Assert.Equal(2, data.Links.Count);
    }

    [Fact]
    public async Task ADirectCopyBypassesRelaysAndAnUnknownHopCannotBecomeABridge()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        foreach (byte n in new byte[] { 1, 2, 3 }) db.UpsertContact(Relay(n));
        db.UpsertContact(Relay(3, 4));
        var blocked = Relay(4);
        blocked.IsBlocked = true;
        db.UpsertContact(blocked);
        db.SaveRxLog(Frame(1, "a", 1));
        db.SaveRxLog(Frame(2, "a"));
        db.SaveRxLog(Frame(3, "b", 2));
        db.SaveRxLog(Frame(4, "b", 1, 3, 2));
        db.SaveRxLog(Frame(5, "c", 1, 4, 2));
        var directed = Frame(6, "d", 1, 2);
        directed.RouteType = (int)RouteType.Direct;
        db.SaveRxLog(directed);
        var report = NetworkExplorer.Build(db, "r", new(1, 7));
        Assert.Empty(report.Links);
        Assert.False(report.Stations.ContainsKey(blocked.PublicKeyHex));
        Assert.Equal(1, report.AlternativeGroups);
        Assert.Equal(1, report.ResolvedGroups);
        Assert.All(report.Stations.Values, item => Assert.Equal(0, item.SharedBy));
        Assert.Equal(1, report.Routes.Sum(p => p.DirectCopies));
    }

    [Fact]
    public async Task MalformedCopyCancelsDependencyAndRepeatedHopsDoNotInflateEdges()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(Relay(0xAB));
        db.UpsertContact(Relay(0xCD));
        db.SaveRxLog(Frame(1, "a", 0xAB, 0xCD, 0xAB, 0xCD));
        var truncated = Frame(2, "a", 0xAB);
        truncated.PathLength = 2;
        db.SaveRxLog(truncated);
        var report = NetworkExplorer.Build(db, "r", new(1, 3));
        Assert.Equal(2, report.Receptions);
        Assert.Equal(0, report.ResolvedGroups);
        Assert.Equal(2, report.Links.Count);
        Assert.All(report.Links, l => Assert.Equal(1, l.Count));
        Assert.All(report.Stations.Values, station => Assert.Equal(1, station.Seen));
        Assert.Equal(1, report.Stations[Relay(0xCD).PublicKeyHex].FinalHops);
    }

    [Fact]
    public async Task SignalBelongsOnlyToLastHopAndTrendsRequireEnoughSamples()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(Relay(1));
        var two = Relay(2);
        db.UpsertContact(two);
        db.UpsertContact(Relay(2, 3));
        foreach (int i in Enumerable.Range(1, 7))
        {
            var rx = Frame(i, "", 1, 1, 2, 1);
            rx.PathLength = PathEncoding.Encode(2, 2);
            rx.Snr = i < 4 ? -4 : 2;
            db.SaveRxLog(rx);
        }
        var report = NetworkExplorer.Build(db, "r", new(1, 7));
        var first = report.Stations[Relay(1).PublicKeyHex];
        var second = report.Stations[two.PublicKeyHex];
        Assert.Equal(6, first.Seen);
        Assert.Null(first.Signal);
        Assert.Equal(0, first.FinalHops);
        Assert.Equal(6, second.FinalHops);
        Assert.Equal(-1d, second.Signal);
        Assert.Equal(6d, second.ChangeDb);
        Assert.Equal(6, Assert.Single(report.Links).Count);
        Assert.Equal(0, report.ResolvedGroups);
        Assert.Null(NetworkExplorer.Build(db, "r", new(1, 6)).Stations[two.PublicKeyHex].ChangeDb);
    }

    [Fact]
    public async Task HealthUsesOnlyLocalTimestampedReadingsAndKeepsWatchesSeparateFromFavourites()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        var favourite = Relay(0xAB);
        favourite.Flags = (int)ContactFlags.Favorite;
        db.UpsertContact(favourite);
        db.UpsertContact(Relay(0xCD));
        void Add(string radio, long at, int? mv, long? up) =>
            db.SaveSnapshot(new() { RadioId = radio, PublicKey = favourite.PublicKey, CapturedAt = at, BatteryMv = mv, Uptime = up });
        Add("r", 1, 4500, 1);
        Add("r", 2, 3990, 40);
        Add("other", 3, 5000, 10);
        Add("r", 4, 3850, null);
        Add("r", 5, null, 65);
        Add("r", 6, 2100, 0);
        var report = NetworkExplorer.Build(db, "r", new(2, 6), Relay(0xCD).PublicKeyHex);
        var one = report.Stations[favourite.PublicKeyHex];
        Assert.True(one.Favourite && !one.Watched);
        Assert.True(report.Stations[Relay(0xCD).PublicKeyHex].Watched);
        Assert.Equal(3990L, one.FirstMv);
        Assert.Equal(3850L, one.LastMv);
        Assert.Equal(4L, one.BatteryAt);
        Assert.Equal(65L, one.Uptime);
        Assert.Equal(5L, one.UptimeAt);
        Assert.Equal(0, one.LastHeard);
        Assert.Throws<OperationCanceledException>(() => NetworkExplorer.Build(db, "r", new(2, 6), token: new(true)));
    }

    [Fact]
    public async Task DirectAdvertAndForwardedAdvertRepresentDifferentFinalHops()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        var source = Relay(7);
        source.Type = (int)ContactType.Chat;
        db.UpsertContact(source);
        db.UpsertContact(Relay(8));
        foreach (var item in new[] { Frame(1, "a"), Frame(2, "a", 8) })
        {
            item.PayloadType = (int)PayloadType.Advert;
            item.PacketPayload = [.. source.PublicKey, .. new byte[68]];
            item.Snr = item.ReceivedAt == 1 ? 5 : -2;
            db.SaveRxLog(item);
        }
        var report = NetworkExplorer.Build(db, "r", new(1, 3));
        Assert.Equal(2, report.Stations[source.PublicKeyHex].Seen);
        Assert.Equal(1, report.Stations[source.PublicKeyHex].FinalHops);
        Assert.Equal(5d, report.Stations[source.PublicKeyHex].Signal);
        Assert.Equal(-2d, report.Stations[Relay(8).PublicKeyHex].Signal);
        Assert.Equal("Relay 7", Assert.Single(report.Links).From.Name);
    }
}
