using MC1.Core.Data;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class PulseTests
{
    [Fact]
    public async Task AdjacentBucketsExcludeOtherRadiosAndFutureData()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        const long end = 1_790_000_000_000;
        const long start = end - NetworkPulse.WindowMs;
        var window = new ActivityWindow(start - NetworkPulse.WindowMs, end);
        void Add(long when, string radio = "a") =>
            db.SaveRxLog(new() { RadioId = radio, ReceivedAt = when, PacketPayload = [1] });
        NetworkPulse Snapshot() => db.ReadPulse("a", MapActivity.Read(db, "a", window, includeLinks: false));

        Add(start - 1);
        Add(start);
        Add(start, "b");
        Add(end);
        Assert.Equal("Collecting a baseline", Snapshot().Trend);
        Add(start - NetworkPulse.WindowMs);
        for (int i = 1; i < 20; i++) Add(end - i);
        var pulse = Snapshot();
        Assert.Equal(20, pulse.Packets);
        Assert.Equal(2, pulse.Previous);
        Assert.Equal("Traffic surge", pulse.Trend);
    }

    [Fact]
    public async Task MaintenanceIsOptInAndScopedToReceivedPacketsOnOneRadio()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        const long now = 1_790_000_000_000, cutoff = now - 7 * 86_400_000L;
        foreach (var id in new[] { "a", "b" })
        {
            db.SaveRxLog(new() { RadioId = id, ReceivedAt = cutoff - 1, PacketPayload = [1] });
            db.SaveRxLog(new() { RadioId = id, ReceivedAt = cutoff, PacketPayload = [2] });
        }
        Assert.Equal(0, db.TrimRxByAge("a", fixture.App.Settings.Current.RxRetentionDays, now));
        Assert.Equal(0, db.TrimRxByAge("a", -1, now));
        Assert.Equal(1, db.TrimRxByAge("a", 7, now));
        Assert.Equal(0, db.TrimRxByAge("a", 7, now));
        Assert.Equal(1, db.TrimRxByAge("b", 7, now));
        Assert.True(db.QuickCheck());
    }
}
