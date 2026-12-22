using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class HomeDashboardTests
{
    [Fact]
    public void LayoutRecoversInvalidItemsAndAppendsNewCards()
    {
        var order = HomeDashboard.Order(["watch", "missing", "map", "map"]);
        Assert.Equal(HomeDashboard.Defaults.Count, order.Length);
        Assert.Equal("watch", order[0]);
        Assert.Equal("map", order[1]);
        Assert.Equal("overview", order[2]);
        Assert.Contains("health", order);
        Assert.Equal(order, HomeDashboard.Move(order, "watch", -1));
        Assert.Equal(order, HomeDashboard.Move(order, "gone", 1));
        Assert.Equal("health", HomeDashboard.Move(order, "health", 0)[0]);
        Assert.Equal("watch", HomeDashboard.Move(order, "watch", order.Length - 1)[^1]);
    }

    [Fact]
    public void TrafficIncludesZerosAndComparesEqualIntervals()
    {
        Assert.Contains("No packets", HomeDashboard.Traffic([99, 0, 0]));
        Assert.Contains("+3", HomeDashboard.Traffic([10, 4, 7]));
        Assert.Contains("-4", HomeDashboard.Traffic([4, 0]));
        Assert.Contains("same", HomeDashboard.Traffic([1, 1]));
    }

    [Fact]
    public void PriorityLabelsRespectUserPreferenceAndDoNotChangeFilters()
    {
        var settings = new AppSettings();
        Assert.Equal(MessageAlertKind.Mention, settings.AlertKind(mention: true));
        Assert.Equal(MessageAlertKind.Favourite, settings.AlertKind(favourite: true));
        Assert.Equal(MessageAlertKind.Normal, settings.AlertKind());
        var output = new TestNotifier();
        ((INotifier)output).ShowMessage("Alex", "Hello", "dm:key", true, settings.AlertKind(favourite: true));
        Assert.Equal(("Alex", "Hello", "dm:key"), Assert.Single(output.Messages));
        settings.MarkPriorityAlerts = false;
        Assert.Equal(MessageAlertKind.Normal, settings.AlertKind(favourite: true));
        Assert.False(settings.NotifyCoverageChanges);
        Assert.True(settings.NotifyWatchReturns);
    }

    [Fact]
    public void CoverageUsesMedianBatchesCooldownAndSeparateRadioState()
    {
        var monitor = new CoverageMonitor();
        long now = 2000;
        double? Batch(string radio, double snr)
        {
            Assert.Null(monitor.Push(radio, now++, double.NaN));
            foreach (var value in new[] { snr, snr, snr, -40 }) Assert.Null(monitor.Push(radio, now++, value));
            return monitor.Push(radio, now++, 40);
        }

        Assert.Null(Batch("a", 1));
        Assert.Null(Batch("a", 6));
        Assert.Equal(-6d, Batch("a", 0));
        Assert.Null(Batch("a", 10));
        now += 899_990;
        Assert.Equal(-10d, Batch("a", 0));
        now += 900_000;
        Assert.Null(Batch("a", 10));
        Assert.Null(Batch("b", -20));
        Assert.Equal(7d, Batch("b", -13));
        monitor.Reset();
        Assert.Null(Batch("b", 8));
    }

    [Fact]
    public async Task AwayCountsOnlyKnownUnambiguousReturnsForSelectedRadio()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(new() { RadioId = "a", PublicKey = [42, .. new byte[31]], Name = "Pine", Type = (int)ContactType.Repeater });
        void Add(long when, string id = "a", RouteType type = RouteType.Flood) =>
            db.SaveRxLog(new() { RadioId = id, ReceivedAt = when, RouteType = (int)type, PathLength = 1, PathNodes = [42] });
        var now = 2 * RepeaterSignal.QuietMs;
        Add(now - RepeaterSignal.QuietMs);
        Add(now - 1, type: RouteType.Direct);
        Add(now - 1, "b");
        Assert.Empty(db.ReadAway("a", now - 10, now).Returned);
        Add(now);
        Add(now + 1);
        Assert.Equal("Pine", Assert.Single(db.ReadAway("a", now - 10, now + 1).Returned).Name);
        Assert.Empty(db.ReadAway("a", now, now + 1).Returned);
        Assert.Empty(db.ReadAway("b", now - 10, now + 1).Returned);
        db.UpsertContact(new() { RadioId = "a", PublicKey = [42, 1, .. new byte[30]], Type = (int)ContactType.Repeater });
        Assert.Empty(db.ReadAway("a", now - 10, now + 1).Returned);
    }
}
