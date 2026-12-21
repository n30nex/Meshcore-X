using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class CoverageSurveyTests
{
    private static ContactRecord Repeater(byte first, byte second = 1, bool blocked = false) => new()
    {
        RadioId = "local", PublicKey = [first, second, .. new byte[30]], Name = $"Hill {first}",
        Latitude = blocked ? 0 : 45, Longitude = blocked ? 0 : -80, IsBlocked = blocked,
        Type = (int)ContactType.Repeater
    };

    private static RxLogRecord Packet(long at, string hash, params byte[] hops) => new()
    {
        RadioId = "local", ReceivedAt = at, PacketHash = hash, RouteType = (int)RouteType.Flood,
        PathLength = PathEncoding.Encode(1, hops.Length), PathNodes = hops, Snr = -2.5
    };

    [Fact]
    public async Task RelayMapCountsEachReceptionOnceEvenWithLoopsAndKeepsLastHopSignalSeparate()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        foreach (var r in new[] { Repeater(1), Repeater(2), Repeater(3), Repeater(3, 2, true) })
            db.UpsertContact(r);
        foreach (var packet in new[]
                 {
                     Packet(5, "old", 2), Packet(10, "A", 1, 3, 1, 2), Packet(11, "a", 1, 2),
                     Packet(12, "", 1, 99), Packet(13, "B", 2, 1), Packet(14, "C", 3), Packet(15, "late", 1)
                 })
            db.SaveRxLog(packet);

        var report = MapActivity.Read(db, "local", new(1, 20), includeLinks: false, relayWindow: new(10, 15));
        Assert.Empty(report.Links);
        var traffic = Assert.IsType<RelayTraffic>(report.Relays);
        Assert.Equal(2, traffic.Stations.Count);
        Assert.Equal((4, 2, 1, 1), (traffic.Packets.Total, traffic.Packets.Distinct,
            traffic.Packets.Repeats, traffic.Packets.Unhashed));
        var hill1 = Assert.Single(traffic.Stations, s => s.Station.Name == "Hill 1").A!;
        Assert.Equal((4, 2, 1), (hill1.Total, hill1.Distinct, hill1.Repeats));
        Assert.Null(hill1.LastSnr);
        Assert.Null(hill1.MedianSnr);
        Assert.Equal(-2.5, Assert.Single(report.Rows, r => r.Station.Name == "Hill 1").A!.LastSnr);
        Assert.Null(MapActivity.Read(db, "local", new(1, 20)).Relays);
        Assert.Throws<ArgumentException>(() =>
            MapActivity.Read(db, "local", new(1, 20), relayWindow: new(0, 15)));
    }

    [Fact]
    public async Task PassiveSurveyAcceptsOnlyKnownFinalRelaysOnTheCurrentRadio()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(Repeater(1));
        db.UpsertContact(Repeater(2));
        db.UpsertContact(Repeater(2, 2, true));
        var index = RepeaterIndex.Load(db, "local");
        Assert.Equal(2, index.Repeaters.Count);
        Assert.Null(index.FinalHop(Packet(1, "ambiguous", 1, 2)));
        Assert.Equal("Hill 1", index.FinalHop(Packet(1, "clear", 2, 1))?.Name);
        var wide = Packet(2, "wide", 2, 1);
        wide.PathLength = PathEncoding.Encode(2, 1);
        Assert.Equal("Hill 2", index.FinalHop(wide)?.Name);
        wide.RadioId = "other";
        Assert.Null(index.FinalHop(wide));
        var rx = Packet(3, "direct", 1);
        rx.RouteType = (int)RouteType.Direct;
        Assert.Null(index.FinalHop(rx));
        rx.RouteType = (int)RouteType.Flood;
        rx.PathLength = 8;
        Assert.Null(index.FinalHop(rx));
        var advert = Packet(4, "advert");
        advert.PayloadType = (int)PayloadType.Advert;
        advert.PacketPayload = [.. Repeater(2).PublicKey, .. new byte[68]];
        Assert.Equal("Hill 2", index.FinalHop(advert)?.Name);
    }

    [Fact]
    public void GpsNeverUsesStaleOrFutureCoordinatesAndNoReplyIsDistinctFromDisconnect()
    {
        var survey = new SignalSurvey();
        var hill = new ActivityStation("AA", "Hill", 40, -80) { IsRepeater = true };
        var fix = new SurveyPosition(42, -82);
        survey.Start("a", null, 1000);
        survey.UpdateGps(fix, 1500, 999);
        Assert.False(survey.Observe("a", hill, SurveyResult.Heard, 2000, 1));
        survey.UpdateGps(fix, 2000, 10);
        survey.UpdateGps(new(42.1, -82), 4000, 10);
        Assert.False(survey.Observe("a", hill, SurveyResult.Heard, 1999, null));
        Assert.False(survey.Observe("b", hill, SurveyResult.Heard, 2000, 1));
        Assert.False(survey.Observe("a", hill, SurveyResult.Reach, 2000, null));
        Assert.False(survey.Observe("a", hill, SurveyResult.Heard, 19001, 1));
        Assert.True(survey.Observe("a", hill, SurveyResult.Reach, 3000, -1));
        Assert.Equal(fix, Assert.Single(survey.Points).Position);
        Assert.True(survey.Observe("a", hill, SurveyResult.NoReply, 6000, null));
        survey.Stop(interrupted: true);
        Assert.Equal(1, survey.Gaps);
        Assert.False(survey.Observe("a", hill, SurveyResult.NoReply, 6001, null));
        Assert.Equal(2, survey.Points.Count);
        survey.Start("a", fix, 7000);
        Assert.False(survey.Observe("a", hill, SurveyResult.Reach, 6999, 1));
        Assert.True(survey.Observe("a", hill, SurveyResult.Heard, 99000, 2));
        survey.Start("b", fix, 100000);
        Assert.Empty(survey.Points);
        Assert.Equal(0, survey.Gaps);
    }

    [Theory]
    [InlineData("43.5, -80.2", true)]
    [InlineData("0,0", false)]
    [InlineData("NaN,179", false)]
    [InlineData("89,12", false)]
    [InlineData("45.1,181", false)]
    [InlineData("43,4,-80,6", false)]
    public void StationaryPointRequiresValidCoordinates(string input, bool valid) =>
        Assert.Equal(valid, SurveyPosition.Parse(input).HasValue);
}
