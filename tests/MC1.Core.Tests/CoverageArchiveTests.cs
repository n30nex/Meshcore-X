using System.Text;
using System.Xml;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class CoverageArchiveTests
{
    private static readonly ActivityStation Hill = new("AB", "Hill", 0, 0) { IsRepeater = true };
    private static readonly SurveyReading Reading = new(new(49.5, -121.8), Hill, SurveyResult.Heard, 1000, 3);

    [Fact]
    public async Task SavedCoverageIsOptionalLocalAndScopedToTheRadio()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertRadio(new() { Id = "one" });
        db.UpsertRadio(new() { Id = "two" });
        var live = new SignalSurvey();
        live.Start("one", null, 10);
        live.UpdateGps(Reading.Position, 101, 10);
        Assert.True(live.Observe("one", Hill, SurveyResult.Heard, Reading.AtMs, 3));
        live.UpdateGps(new(49.52, -121.8), 1100, 15);
        Assert.True(live.Observe("one", Hill, SurveyResult.NoReply, 1200, null));
        live.Stop(true);
        Assert.Empty(db.CoverageHistory("one"));
        var id = db.SaveCoverage("one", live.Points.ToArray(), live.Gaps)!.Value;
        var other = new AppDatabase(db.Path);
        var summary = Assert.Single(other.CoverageHistory("one"));
        Assert.Equal((id, 2L, 1L), (summary.Id, summary.Samples, summary.Gaps));
        Assert.NotEmpty(summary.Label);
        Assert.Empty(other.CoverageHistory("two"));
        Assert.Empty(other.ReadCoverage("two", id));
        other.DeleteCoverage("two", id);
        var restored = new SignalSurvey();
        restored.Load("one", other.ReadCoverage("one", id), checked((int)summary.Gaps));
        Assert.Equal(live.Points.ToArray(), restored.Points.ToArray());
        Assert.False(restored.Recording);
        Assert.Throws<InvalidOperationException>(() => restored.Load("one", [Reading with { Position = default }], 0));
        Assert.Equal(2, restored.Points.Count);
        db.DeleteRadioData("one");
        Assert.Empty(db.CoverageHistory("one"));
    }

    [Fact]
    public async Task SavingAtCapacityDoesNotDiscardOldSurveys()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertRadio(new() { Id = "test" });
        var tooMany = Enumerable.Repeat(Reading, SignalSurvey.Capacity + 1).ToArray();
        Assert.Throws<InvalidOperationException>(() => db.SaveCoverage("test", tooMany, 0));
        for (int i = 0; i < AppDatabase.CoverageLimit; i++) Assert.NotNull(db.SaveCoverage("test", [Reading], 0));
        var rows = db.CoverageHistory("test");
        Assert.Null(db.SaveCoverage("test", [Reading], 0));
        Assert.Equal(rows, db.CoverageHistory("test"));
        db.DeleteCoverage("test", rows[0].Id);
        Assert.Empty(db.ReadCoverage("test", rows[0].Id));
        Assert.NotNull(db.SaveCoverage("test", [Reading], 0));
    }

    private static MemoryStream Gpx(string text) => new(Encoding.UTF8.GetBytes(text));

    [Fact]
    public async Task TracksMatchOnlyFreshKnownFinalHopsInOrder()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(new ContactRecord
        {
            RadioId = "one", PublicKey = [0xAB, .. new byte[31]], Name = "Hill", Type = (int)ContactType.Repeater
        });
        void Add(int seconds, bool direct = false) => db.SaveRxLog(new()
        {
            RadioId = "one", ReceivedAt = seconds * 1000, Snr = 12.5,
            PathNodes = [0xAB], PathLength = PathEncoding.Encode(1, 1),
            RouteType = (int)(direct ? RouteType.Direct : RouteType.Flood)
        });
        Add(2);
        Add(20);
        Add(42);
        Add(8, true);
        Add(57);
        Add(6);
        using var stream = Gpx("""
            <gpx xmlns="http://www.topografix.com/GPX/1/1">
              <trk><trkseg>
                <trkpt lat="49" lon="-121"><time>1970-01-01T00:00:41Z</time></trkpt>
                <trkpt lat="48" lon="-122"><time>1970-01-01T00:00:03+00:00</time></trkpt>
                <trkpt lat="50" lon="-121"><time>1970-01-01T00:00:19</time></trkpt>
              </trkseg></trk>
            </gpx>
            """);
        var rows = CoverageTrack.Match(db, "one", stream);
        Assert.Equal([6000L, 42000L], rows.Select(r => r.AtMs));
        Assert.Equal([48d, 49d], rows.Select(r => r.Position.Latitude));
        Assert.Empty(db.CoverageHistory("one"));
        using var xml = Gpx("<!DOCTYPE gpx><gpx/>");
        Assert.Throws<XmlException>(() => CoverageTrack.Match(db, "one", xml));
        using var bad = Gpx("<gpx><trkpt lat='100' lon='1'><time>1970-01-01T00:00:41Z</time></trkpt></gpx>");
        Assert.Throws<InvalidDataException>(() => CoverageTrack.Match(db, "one", bad));
    }
}
