using System.Text.Json;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public class WorkspaceSettingsTests
{
    [Fact]
    public void ExistingProfilesKeepNotificationDefaultsAndRoundTripPreferences()
    {
        var settings = JsonSerializer.Deserialize<AppSettings>("""{"BeaconRegion":"YKF","NotifyRoomMessages":false}""", SettingsStore.JsonOptions)!;
        Assert.True(settings.AllowsAlerts());
        Assert.False(settings.NotifyFavoritesOnly);
        Assert.False(settings.NotifyMentionsOnly);
        Assert.False(settings.QuietHoursEnabled);
        Assert.Equal(14, settings.ChatFontSize);
        Assert.Equal(310, settings.ChatSidebarWidth);
        settings.ChatFontSize = 18;
        settings.QuietHoursEnabled = true;
        settings.QuietHoursStart = new TimeSpan(20, 45, 0);
        settings.NotifyMentionsOnly = true;
        var json = JsonSerializer.Serialize(settings, SettingsStore.JsonOptions);
        var restored = JsonSerializer.Deserialize<AppSettings>(json, SettingsStore.JsonOptions)!;
        Assert.Equal("YKF", restored.BeaconRegion);
        Assert.False(restored.NotifyRoomMessages);
        Assert.True(restored.NotifyMentionsOnly);
        Assert.True(restored.QuietHoursEnabled);
        Assert.Equal(settings.QuietHoursStart, restored.QuietHoursStart);
        Assert.Equal(18, restored.ChatFontSize);
    }

    [Theory]
    [InlineData(22, 7, 21, 59, false)]
    [InlineData(22, 7, 22, 0, true)]
    [InlineData(22, 7, 0, 0, true)]
    [InlineData(22, 7, 6, 59, true)]
    [InlineData(22, 7, 7, 0, false)]
    [InlineData(8, 16, 7, 59, false)]
    [InlineData(8, 16, 8, 0, true)]
    [InlineData(8, 16, 16, 0, false)]
    [InlineData(7, 7, 16, 0, true)]
    public void QuietHoursUseLocalTime(int start, int end, int hour, int minute, bool quiet)
    {
        var settings = new AppSettings
        {
            QuietHoursEnabled = true,
            QuietHoursStart = TimeSpan.FromHours(start),
            QuietHoursEnd = TimeSpan.FromHours(end),
        };
        var now = new TimeSpan(hour, minute, 0);
        Assert.Equal(quiet, settings.IsQuiet(now));
        settings.QuietHoursEnabled = false;
        Assert.False(settings.IsQuiet(now));
    }

    [Fact]
    public void FavouriteFilterUsesTheRadioFlagAndNeverOverridesMuteOrBlocks()
    {
        var contact = new ContactRecord { IsPinned = true };
        var settings = new AppSettings { NotifyFavoritesOnly = true };
        Assert.False(settings.AllowsDirectAlert(contact));
        contact.Flags = (int)ContactFlags.Favorite;
        Assert.True(settings.AllowsDirectAlert(contact));
        contact.NotificationLevel = (int)NotificationLevel.Muted;
        Assert.False(settings.AllowsDirectAlert(contact));
        contact.NotificationLevel = (int)NotificationLevel.All;
        contact.IsBlocked = true;
        Assert.False(settings.AllowsDirectAlert(contact));
        contact.IsBlocked = false;
        settings.NotifyDirectMessages = false;
        Assert.False(settings.AllowsDirectAlert(contact));
    }

    [Fact]
    public async Task BackgroundChannelDeliveryAlertsOnceEvenWhenTheThreadWasLeftOpen()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var channel = app.Channels.GetAll().Single(c => c.Name == "#test");
        var key = MessageService.ChannelKey(channel.Idx);
        app.Messages.SetConversationOpen(key, true);
        app.Messages.MarkRead(key);
        var now = DateTimeOffset.UtcNow;
        var packet = new ChannelMessage((byte)channel.Idx, 1, 0, now, "Alice: Screen off", 8);
        app.Messages.AppIsForeground = false;
        app.Messages.IngestChannel(packet, false);
        app.Messages.IngestChannel(packet, false);
        Assert.Equal(1, app.Messages.UnreadCount(key));
        MessageRecord Stored(string text) =>
            app.Db.GetChannelMessages(channel.RadioId, channel.Idx, 20).Single(m => m.Text == text);
        Assert.False(Stored("Screen off").IsRead);
        Assert.Single(fixture.Notifier.Messages, m => m.Key == key && m.Body == "Alice: Screen off");

        string? cleared = null;
        app.Messages.ConversationRead += k => cleared = k;
        app.Messages.AppIsForeground = true;
        app.Messages.MarkRead(key);
        Assert.Equal(key, cleared);
        Assert.True(Stored("Screen off").IsRead);
        app.Messages.IngestChannel(new ChannelMessage((byte)channel.Idx, 1, 0, now, "Alice: Screen on", 8), false);
        Assert.Equal(0, app.Messages.UnreadCount(key));
        Assert.True(Stored("Screen on") is { IsRead: true, MentionSeen: true });
        Assert.DoesNotContain(fixture.Notifier.Messages, m => m.Body == "Alice: Screen on");

        app.Messages.IngestChannel(new ChannelMessage((byte)channel.Idx, 1, 0, now, "Alice: Queued", 8), true);
        Assert.Equal(1, app.Messages.UnreadCount(key));
        Assert.False(Stored("Queued").IsRead);
    }

    [Fact]
    public async Task ReadingEarlierMessagesPreservesUnseenMentionsWithoutForegroundAlerts()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var channel = app.Channels.GetAll().Single(c => c.Name == "#test");
        var key = MessageService.ChannelKey(channel.Idx);
        app.Messages.MarkRead(key);
        app.Messages.SetConversationOpen(key, true, followingLatest: false);
        var packet = new ChannelMessage((byte)channel.Idx, 1, 0, DateTimeOffset.UtcNow, "Alice: @[Demo Radio] still there?", 8);
        app.Messages.IngestChannel(packet, false);
        app.Messages.IngestChannel(packet, false);
        Assert.True(app.Messages.IsConversationOpen(key));
        Assert.False(app.Messages.IsSeenOnArrival(key));
        Assert.DoesNotContain(fixture.Notifier.Messages, m => m.Key == key && m.Body.Contains("still there?"));
        Assert.True(app.Db.GetChannel(channel.RadioId, channel.Idx) is { UnreadCount: 1, UnreadMentions: 1 });
        MessageRecord Stored() => app.Db.GetChannelMessages(channel.RadioId, channel.Idx, 20)
            .Single(m => m.Text == "@[Demo Radio] still there?");
        Assert.True(Stored() is { IsRead: false, MentionSeen: false });
        app.Messages.SetConversationOpen(key, true, followingLatest: true);
        app.Messages.MarkRead(key);
        Assert.True(Stored() is { IsRead: true, MentionSeen: true });
        Assert.False(app.Messages.IsUnread(key));
    }

    [Fact]
    public async Task ChannelFiltersSuppressAlertsWithoutDiscardingMessages()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var channel = app.Channels.GetAll().Single(c => c.Name == "#test");
        var settings = app.Settings.Current;
        void Receive(string text) =>
            app.Messages.IngestChannel(new ChannelMessage((byte)channel.Idx, 1, 0, DateTimeOffset.UtcNow, $"Alice: {text}", 8), false);

        settings.NotifyMentionsOnly = true;
        Receive("ordinary message");
        Receive("@[Demo Radio] global filter");
        settings.NotifyMentionsOnly = false;
        app.Channels.SetNotificationLevel(channel, NotificationLevel.MentionsOnly);
        Receive("channel filter");
        Receive("@[Demo Radio] channel mention");
        app.Channels.SetNotificationLevel(channel, NotificationLevel.Muted);
        Receive("@[Demo Radio] muted");
        app.Channels.SetNotificationLevel(channel, NotificationLevel.All);
        settings.QuietHoursStart = settings.QuietHoursEnd;
        settings.QuietHoursEnabled = true;
        Receive("@[Demo Radio] quiet");
        settings.QuietHoursEnabled = false;
        settings.NotificationsEnabled = false;
        Receive("@[Demo Radio] disabled");

        var messages = app.Db.GetChannelMessages(app.RadioId!, channel.Idx);
        Assert.Contains(messages, m => m.Text == "@[Demo Radio] quiet" && m.ContainsSelfMention);
        Assert.Contains(messages, m => m.Text == "@[Demo Radio] muted");
        var alerts = fixture.Notifier.Messages.Where(m => m.Title == "#test" && m.Body.StartsWith("Alice: ")).ToList();
        Assert.Contains(alerts, m => m.Body.EndsWith("global filter"));
        Assert.Contains(alerts, m => m.Body.EndsWith("channel mention"));
        Assert.DoesNotContain(alerts, m => m.Body.EndsWith("ordinary message") || m.Body.EndsWith("channel filter")
            || m.Body.EndsWith("quiet") || m.Body.EndsWith("muted") || m.Body.EndsWith("disabled"));
    }
}
