using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class MapActivityTests
{
    private static ContactRecord Station(byte id, byte second = 1) => new()
    {
        RadioId = "r", PublicKey = [id, second, .. new byte[30]], Name = $"Node {id}",
        Type = (int)ContactType.Repeater, Latitude = 46, Longitude = -78
    };

    private static RxLogRecord Packet(long ms, string hash, params byte[] path) => new()
    {
        RadioId = "r", ReceivedAt = ms, PacketHash = hash, RouteType = (int)RouteType.Flood,
        PathLength = PathEncoding.Encode(1, path.Length), PathNodes = path
    };

    [Fact]
    public async Task DayCountsAllReceptionsInAdjacentHoursForOneRadio()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        const long start = 1000, hour = 3_600_000;
        var other = Packet(start, "other", 9);
        other.RadioId = "other";
        db.SaveRxLog(other);
        foreach (var offset in new[] { -1, 0, hour - 1, hour, 24 * hour - 1, 24 * hour })
            db.SaveRxLog(Packet(start + offset, "repeat", 9));
        var day = MapActivity.Read(db, "r", new(start, start + 24 * hour)).A;
        Assert.Equal(24, day.HourlyPackets.Count);
        Assert.Equal(2, day.HourlyPackets[0]);
        Assert.Equal(1, day.HourlyPackets[1]);
        Assert.Equal(1, day.HourlyPackets[^1]);
        Assert.Equal(4, day.HourlyPackets.Sum());
        Assert.Equal(day.Counts.Total, day.HourlyPackets.Sum());
        Assert.Empty(MapActivity.Read(db, "r", new(start, start + hour)).A.HourlyPackets);
    }

    [Fact]
    public async Task AnchorsToLastOnThisRadioAndKeepsBoundaryRepeats()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertContact(Station(1));
        var other = Packet(5000, "other", 1);
        other.RadioId = "other";
        db.SaveRxLog(other);
        db.SaveRxLog(Packet(1000, "outside", 1));
        db.SaveRxLog(Packet(1001, "same", 1));
        db.SaveRxLog(Packet(1999, "", 1));
        db.SaveRxLog(Packet(2000, "SAME", 1));
        Assert.Equal((1000L, 2000L), db.GetActivityRange("r")!.Value);
        Assert.Null(db.GetActivityRange("empty"));
        var report = MapActivity.Read(db, "r", ActivityWindow.EndingAt(2000, TimeSpan.FromSeconds(1)));
        var a = Assert.Single(report.Rows).A!;
        Assert.Equal(3, a.Total);
        Assert.Equal(1, a.Distinct);
        Assert.Equal(1, a.Repeats);
        Assert.Equal(1, a.Unhashed);
        Assert.Equal(2000, a.LastMs);
        Assert.Equal(3, report.A.Mapped);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task OnlyUnambiguousFinalFloodHopsGetSignal(int width)
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertContact(Station(1));
        db.UpsertContact(Station(2));
        var collision = Station(2, 2);
        collision.Latitude = collision.Longitude = 0;
        db.UpsertContact(collision);
        db.SaveRxLog(Packet(1, "ambiguous", 2));
        var bad = Packet(2, "bad", 1);
        bad.PathLength = 2;
        db.SaveRxLog(bad);
        var source = Packet(3, "source", 1);
        source.RouteType = (int)RouteType.Direct;
        db.SaveRxLog(source);
        var valid = Packet(4, "valid", [.. Station(1).PublicKey[..width], .. Station(2).PublicKey[..width]]);
        valid.PathLength = PathEncoding.Encode(width, 2);
        valid.Snr = -7.5;
        db.SaveRxLog(valid);
        var report = MapActivity.Read(db, "r", new(1, 5));
        Assert.Equal(4, report.A.Counts.Total);
        Assert.Equal(1, report.A.Identified);
        var row = Assert.Single(report.Rows);
        Assert.Equal("Node 2", row.Station.Name);
        Assert.Equal(-7.5, row.A!.MedianSnr);
    }

    [Fact]
    public async Task DirectedLinksNeverBridgeMissingOrAmbiguousHopsAndCountLoopsOnce()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        foreach (var n in new[] { Station(1), Station(2), Station(3), Station(4), Station(4, 2) }) db.UpsertContact(n);
        db.SaveRxLog(Packet(1, "loop", 1, 2, 1, 2));
        db.SaveRxLog(Packet(2, "loop", 1, 2, 77, 3));
        db.SaveRxLog(Packet(3, "collision", 2, 4, 3));
        var report = MapActivity.Read(db, "r", new(1, 4));
        Assert.Equal(2, report.Links.Count);
        var forward = Assert.Single(report.Links, l => l.From.Name == "Node 1");
        Assert.Equal("Node 2", forward.To.Name);
        Assert.Equal(2, forward.Total);
        Assert.Equal(1, forward.Distinct);
        Assert.Equal(1, forward.Repeats);
        Assert.Equal(2, forward.LastMs);
    }

    [Fact]
    public async Task PairedDeltasIgnoreStationsPresentOnOneSideAndMissingSignal()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertContact(Station(1));
        db.UpsertContact(Station(2));
        var advert = Packet(1, "direct");
        advert.PayloadType = (int)PayloadType.Advert;
        advert.PacketPayload = [.. Station(1).PublicKey, .. new byte[69]];
        advert.Snr = 4;
        db.SaveRxLog(advert);
        var repeat = Packet(2, "repeat", 1);
        repeat.Snr = 6;
        db.SaveRxLog(repeat);
        var same = Packet(3, "same", 1);
        same.Snr = 7;
        same.Rssi = -100;
        db.SaveRxLog(same);
        db.SaveRxLog(Packet(4, "new", 2));
        var report = MapActivity.Read(db, "r", new(1, 3), new(3, 5));
        Assert.Equal(2, report.Rows.Count);
        Assert.Equal(1, Assert.Single(report.Rows, row => row.Matched).A!.DirectAdverts);
        Assert.Equal(4, report.Rows[0].A!.MinSnr);
        Assert.Equal(6, report.Rows[0].A!.MaxSnr);
        Assert.Equal(2, report.PairedSnrDelta);
        Assert.Null(report.PairedRssiDelta);
        Assert.Throws<ArgumentException>(() => MapActivity.Read(db, "r", new(1, 4), new(3, 5)));
    }
}
