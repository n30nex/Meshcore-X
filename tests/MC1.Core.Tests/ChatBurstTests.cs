using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public class ChatBurstTests
{
    [Fact]
    public void SameChatGroupsOnceAndOnlyFirstMentionBreaksThrough()
    {
        var b = new ChatBursts();
        var settings = new AppSettings { HideAlertText = true };
        ChatAlert Add(long at, bool mention = false, string radio = "A", string slot = "1", string key = "ch:1") =>
            b.Next(settings, radio, key, slot, "Group", "sensitive", true, MessageAlertKind.Normal, mention, at);
        var one = Add(1);
        Assert.True(one.Silent);
        Assert.DoesNotContain("sensitive", one.Body);
        var two = Add(120, true);
        Assert.Equal(2, two.Count);
        Assert.NotEqual(one.DisplayTitle, two.DisplayTitle);
        Assert.Equal(AlertCue.Mention, two.Cue);
        Assert.DoesNotContain("sensitive", two.Body);
        Assert.Equal(MessageAlertKind.Mention, Add(125).Kind);
        Assert.True(Add(150, true).Silent);
        Assert.Equal("Group", Add(151, radio: "B").DisplayTitle);
        Assert.Equal("Group", Add(152, slot: "replacement").DisplayTitle);
        Assert.Equal("Group", Add(9000, true, slot: "replacement").DisplayTitle);
        var firstDm = Add(9100, key: "dm:2");
        Assert.Equal(AlertCue.Direct, firstDm.Cue);
        Assert.True(Add(9200, key: "dm:2").Silent);
        b.Read("A", "dm:2");
        Assert.False(Add(9300, key: "dm:2").Silent);
    }

    [Fact]
    public void ImportantChatModePreservesPerChannelMutes()
    {
        var settings = new AppSettings { ImportantChatsOnly = true };
        var channel = new MC1.Core.Models.ChannelRecord { Idx = 1, Name = "#test", RadioId = "radio", Secret = new byte[16], NotificationLevel = (int)MC1.Core.Models.NotificationLevel.All };
        Assert.False(settings.AllowsChannelAlert(channel, false));
        Assert.True(settings.AllowsChannelAlert(channel, true));
        channel.NotificationLevel = (int)MC1.Core.Models.NotificationLevel.Muted;
        Assert.False(settings.AllowsChannelAlert(channel, true));
    }

    [Fact]
    public void SnoozeExpiresWithoutDisablingQuietHoursOrOtherRules()
    {
        var now = DateTimeOffset.Parse("2026-12-12T20:00:00-05:00");
        var settings = new AppSettings { PauseAlertsUntil = now.AddHours(1), QuietHoursEnabled = true };
        Assert.False(settings.AllowsAlertsAt(now));
        Assert.True(settings.AllowsAlertsAt(now.AddHours(1)));
        Assert.False(settings.AllowsAlertsAt(now.AddHours(2)));
        settings.NotificationsEnabled = false;
        Assert.False(settings.AllowsAlertsAt(now.AddHours(1)));
    }
}
