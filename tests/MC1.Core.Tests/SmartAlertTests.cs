using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class SmartAlertTests
{
    [Theory]
    [InlineData("@[Demo Radio] hello", true, true)]
    [InlineData("Hi @demo radio!", false, true)]
    [InlineData("(@Demo Radio)", false, true)]
    [InlineData("@Demo Radio.", false, true)]
    [InlineData("@Demo Radio-2", false, false)]
    [InlineData("user@Demo Radio", false, false)]
    [InlineData("@Demo Radio.com", false, false)]
    [InlineData("https://example.org/@Demo Radio", false, false)]
    [InlineData("@Demo RadioWest", false, false)]
    [InlineData("No mention @", false, false)]
    public void PlainMentionsRequireOptInAndExactBoundaries(string text, bool ordinary, bool enabled)
    {
        Assert.Equal(ordinary, new SmartAlertOptions().Mentions(text, "Demo Radio"));
        Assert.Equal(enabled, new SmartAlertOptions { PlainMentions = true }.Mentions(text, "Demo Radio"));
    }

    [Fact]
    public void ReturningAndFavouriteStationsRespectMutingAndKnownHistory()
    {
        const long now = 3_000_000;
        var node = new ContactRecord
        {
            PublicKey = new byte[32], Type = (int)ContactType.Repeater, Flags = (int)ContactFlags.Favorite
        };
        var enabled = new SmartAlertOptions { FavouriteAdverts = true, ReturningRepeaters = true };
        Assert.Null(SmartAlertMonitor.Classify(node, new(), now));
        Assert.Equal(StationAlert.FavouriteAdvert, SmartAlertMonitor.Classify(node, enabled, now));
        node.LastHeard = now - RepeaterSignal.QuietMs + 1;
        Assert.Equal(StationAlert.FavouriteAdvert, SmartAlertMonitor.Classify(node, enabled, now));
        node.LastHeard--;
        Assert.Equal(StationAlert.RepeaterReturn, SmartAlertMonitor.Classify(node, enabled, now));
        node.NotificationLevel = (int)NotificationLevel.Muted;
        Assert.Null(SmartAlertMonitor.Classify(node, enabled, now));
        node.NotificationLevel = (int)NotificationLevel.All;
        node.IsBlocked = true;
        Assert.Null(SmartAlertMonitor.Classify(node, enabled, now));
    }

    [Fact]
    public void CooldownsAreIndependentAndDoNotSuppressANewRadio()
    {
        var alerts = new SmartAlertMonitor();
        Assert.True(alerts.TryClaim("A", StationAlert.NewNode, 0, 5));
        Assert.True(alerts.TryClaim("A", StationAlert.WatchReturn, 1, 5));
        Assert.False(alerts.TryClaim("A", StationAlert.NewNode, 299_999, 5));
        Assert.True(alerts.TryClaim("A", StationAlert.NewNode, 300_000, 5));
        Assert.True(alerts.TryClaim("B", StationAlert.NewNode, 300_001, 5));
        Assert.False(alerts.TryClaim("B", StationAlert.NewNode, 300_002, -2));
    }

    [Fact]
    public void StrongSignalRequiresThreeOfFiveAndARealTransition()
    {
        var alerts = new SmartAlertMonitor();
        long at = 10;
        bool Read(double? sample) => alerts.SignalRising("A", ++at, sample, 12);
        Assert.False(Read(double.NaN));
        Assert.False(Read(null));
        Assert.False(Read(12));
        Assert.False(Read(13));
        Assert.False(Read(0));
        Assert.False(Read(-1));
        Assert.True(Read(12));
        for (var i = 0; i < 5; i++) Assert.False(Read(16));
        for (var i = 0; i < 5; i++) Assert.False(Read(3));
        for (var i = 0; i < 4; i++) Assert.False(Read(16));
        Assert.False(alerts.SignalRising("A", 1, 15, 12));
        at += 16 * 60_000;
        Assert.False(Read(16));
        for (var i = 0; i < 3; i++) Assert.False(Read(12));
        Assert.True(Read(12));
        Assert.False(alerts.SignalRising("B", 1, 15, 12));
    }

    [Fact]
    public async Task SyncSummarisesBacklogThenLiveMentionsHonourMutesAndQuietHours()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var app = f.App;
        var summary = Assert.Single(f.Notifier.Infos, i => i.Title == "While disconnected");
        Assert.Equal("8 new messages", summary.Body);
        Assert.Empty(f.Notifier.Messages);
        var channel = app.Channels.GetAll().Single(c => c.Name == "#test");
        void Receive(string text) =>
            app.Messages.IngestChannel(new ChannelMessage((byte)channel.Idx, 1, 0,
                DateTimeOffset.UtcNow, $"Alice: {text}", 8), false);
        var settings = app.Settings.Current;
        settings.NotifyMentionsOnly = true;
        Receive("@Demo Radio opt out");
        settings.SmartAlerts = new SmartAlertOptions { PlainMentions = true };
        Receive("@Demo Radio opt in");
        app.Channels.SetNotificationLevel(channel, NotificationLevel.Muted);
        Receive("@Demo Radio muted");
        app.Channels.SetNotificationLevel(channel, NotificationLevel.All);
        settings.QuietHoursEnabled = true;
        settings.QuietHoursStart = settings.QuietHoursEnd;
        Receive("@Demo Radio quiet");
        Assert.Equal("Alice: @Demo Radio opt in", Assert.Single(f.Notifier.Messages).Body);
        Assert.Contains(app.Db.GetChannelMessages(channel.RadioId, channel.Idx),
            m => m.Text == "@Demo Radio muted" && m.ContainsSelfMention);
        Assert.False(app.ClaimStationAlert(channel.RadioId, StationAlert.NewNode));
    }

    [Fact]
    public async Task OneEligibleQueuedMessagePreservesItsDestination()
    {
        await using var f = new AppFixture();
        f.App.Settings.Current.NotifyChannelMessages = false;
        await f.ConnectAsync();
        var alice = f.App.Contacts.GetAll().Single(c => c.Name == "Alice");
        Assert.Equal(MessageService.DmKey(alice.Id), Assert.Single(f.Notifier.Messages).Key);
        Assert.DoesNotContain(f.Notifier.Infos, i => i.Title == "While disconnected");
    }

    [Fact]
    public void OnlyBusyHealthyBackgroundLinksMaySkipABatteryPoll()
    {
        Assert.True(MeshApp.CanSkipBackgroundPoll(400_000, 395_000, 200_000, 50));
        Assert.False(MeshApp.CanSkipBackgroundPoll(400_000, 395_000, 0, 50));
        Assert.False(MeshApp.CanSkipBackgroundPoll(400_000, 395_000, 40_000, 50));
        Assert.False(MeshApp.CanSkipBackgroundPoll(400_000, 395_000, 200_000, 20));
        Assert.False(MeshApp.CanSkipBackgroundPoll(400_000, 310_000, 200_000, 90));
        Assert.False(MeshApp.CanSkipBackgroundPoll(400_000, 395_000, 200_000, null));
    }

    [Fact]
    public void BatterySavingRetryDelayOnlyAppliesToProlongedAndroidBackgroundLoss()
    {
        int Delay(int attempt, bool background = true, ConnectionKind kind = ConnectionKind.Bluetooth) =>
            MeshApp.ReconnectDelaySeconds(kind, attempt, false, true, background);
        Assert.Equal(2, Delay(1));
        Assert.Equal(30, Delay(6));
        Assert.Equal(60, Delay(7));
        Assert.Equal(120, Delay(10));
        Assert.Equal(30, Delay(10, false));
        Assert.Equal(30, Delay(10, true, ConnectionKind.Tcp));
    }
}
