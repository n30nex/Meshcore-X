using Dapper;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class DatabaseQueryTests
{
    [Fact]
    public async Task LatePrimaryAndAdditionalPathsRespectEncodedHopWidth()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var message = new MessageRecord { RadioId = "r", ChannelIndex = 2 };
        db.SaveMessage(message);
        var rx = new RxLogRecord
        {
            RadioId = "r", ChannelIndex = 2, PathNodes = [0xAB, 0xCD], PathLength = 2,
            RouteType = 1, RegionScope = "ykf", ReceivedAt = 123, Snr = 4, Rssi = -92
        };
        Assert.True(db.TryRecordReception(message, rx));
        Assert.False(db.TryRecordReception(message, rx)); // A concurrent reader may still have no primary.
        var primary = db.GetMessage(message.Id)!;
        Assert.Equal(rx.PathNodes, primary.PathNodes);
        Assert.Equal(2, primary.PathLength);
        Assert.Equal(1, primary.RouteType);
        Assert.Equal("ykf", primary.RegionScope);
        Assert.Equal(0, primary.HeardRepeats);
        rx.Id = "same";
        Assert.False(db.TryRecordReception(primary, rx));

        rx.Id = "wide";
        rx.PathLength = 0x41;
        Assert.True(db.TryRecordReception(primary, rx));
        rx.Id = "wide-again";
        Assert.False(db.TryRecordReception(primary, rx));
        var repeat = Assert.Single(db.GetRepeats(message.Id));
        Assert.Equal("wide", repeat.RxLogEntryId);
        Assert.Equal(0x41, repeat.PathLength);
        Assert.Equal(rx.ReceivedAt, repeat.ReceivedAt);
        Assert.Equal(rx.Snr, repeat.Snr);
        Assert.Equal(rx.Rssi, repeat.Rssi);
        Assert.Equal(1, db.GetMessage(message.Id)!.HeardRepeats);
    }

    [Fact]
    public async Task EachOutgoingCaptureCountsOnceEvenWhenThePathIsRepeated()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var message = new MessageRecord { RadioId = "r", ChannelIndex = 0, Direction = 1 };
        var rx = new RxLogRecord { RadioId = "r", ChannelIndex = 0, PathNodes = [1], PathLength = 1 };
        Assert.False(db.TryRecordReception(message, rx));
        db.SaveMessage(message);
        Assert.True(db.TryRecordReception(message, rx));
        Assert.False(db.TryRecordReception(message, rx));
        rx.Id = "another";
        Assert.True(db.TryRecordReception(message, rx));
        Assert.Equal(2, db.GetMessage(message.Id)!.HeardRepeats);
        Assert.Equal(2, db.GetRepeats(message.Id).Count);
        db.ResetHeardRepeats(message.Id);
        Assert.Equal(0, db.GetMessage(message.Id)!.HeardRepeats);
        Assert.Empty(db.GetRepeats(message.Id));
    }

    [Fact]
    public async Task ChatPagesCanOmitCachedPicturesWithoutLosingReadStateOrRxMetadata()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        foreach (bool channel in new[] { false, true })
        {
            var id = channel ? "public" : "dm";
            db.SaveMessage(new()
            {
                Id = id, RadioId = "r", ChannelIndex = channel ? 0 : null, ContactId = channel ? null : "c",
                Text = "https://example.com/", IsRead = true, MentionSeen = true, HeardRepeats = 2,
                PathNodes = [1, 2], LinkPreviewFetched = true, LinkPreviewUrl = "https://example.com/",
                LinkPreviewTitle = "Example", LinkPreviewImage = [3, 4]
            });
            var row = Assert.Single(channel
                ? db.GetChannelMessages("r", 0, includePreviewImages: false)
                : db.GetDirectMessages("c", includePreviewImages: false));
            Assert.Equal(id, row.Id);
            Assert.True(row.IsRead && row.MentionSeen && row.LinkPreviewFetched);
            Assert.Equal(2, row.HeardRepeats);
            Assert.Equal(new byte[] { 1, 2 }, row.PathNodes);
            Assert.Equal("Example", row.LinkPreviewTitle);
            Assert.Null(row.LinkPreviewImage);
            Assert.Equal(new byte[] { 3, 4 }, db.GetMessage(id)!.LinkPreviewImage);
        }
    }

    [Fact]
    public async Task ChatPreviewsRespectRadioVisibilityOrderingAndRoomTimeUnits()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertContact(new() { Id = "contact", RadioId = "r", PublicKey = [1] });
        db.UpsertContact(new() { Id = "blocked", RadioId = "r", PublicKey = [2], IsBlocked = true });
        db.UpsertChannel(new() { RadioId = "r", Idx = 0 });
        db.UpsertChannel(new() { RadioId = "r", Idx = 1 });
        db.UpsertChannel(new() { RadioId = "other", Idx = 0 });
        db.UpsertRemoteSession(new() { Id = "room", IsRoom = true, RadioId = "r" });
        db.SaveMessage(new() { RadioId = "r", ContactId = "contact", SortDate = 9, Text = "first" });
        db.SaveMessage(new() { RadioId = "r", ContactId = "contact", SortDate = 9, Text = "second", Direction = 1, LinkPreviewImage = [1, 2] });
        db.SaveMessage(new() { RadioId = "r", ContactId = "blocked" });
        db.SaveMessage(new() { RadioId = "r", ContactId = "archived" });
        db.SaveMessage(new() { RadioId = "r", ChannelIndex = 0, SortDate = 5, Text = "public", SenderName = "Alex" });
        db.SaveMessage(new() { RadioId = "r", ChannelIndex = 0, SortDate = 4, Text = "late arrival" });
        db.SaveMessage(new() { RadioId = "other", ChannelIndex = 0, SortDate = 10, Text = "other radio" });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 42, CreatedAt = 2, Text = "newest", AuthorName = "Ben" });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 42, CreatedAt = 1, Text = "older" });

        var previews = db.GetChatPreviews("r");
        Assert.Equal(3, previews.Count);
        var dm = previews[MessageService.DmKey("contact")];
        Assert.Equal("second", dm.Text);
        Assert.True(dm.IsOutgoing);
        Assert.Equal(9, dm.SortDate);
        Assert.Equal(new byte[] { 1, 2 }, db.GetDirectMessages("contact")[^1].LinkPreviewImage);
        Assert.True(db.HasArchivedDms("r"));
        Assert.Equal("archived", Assert.Single(db.GetArchivedDms("r")).ContactId);
        Assert.False(db.HasArchivedDms("other"));
        var ch = previews[MessageService.ChannelKey(0)];
        Assert.Equal("public", ch.Text);
        Assert.Equal("Alex", ch.SenderName);
        var room = previews[MessageService.RoomKey("room")];
        Assert.Equal("newest", room.Text);
        Assert.Equal("Ben", room.SenderName);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(42), room.Date);
        db.DeleteRemoteSession("room");
        Assert.DoesNotContain(MessageService.RoomKey("room"), db.GetChatPreviews("r").Keys);
    }

    [Fact]
    public async Task TrimmingKeepsMostRecentRowsAcrossTiesAndLeavesOtherRadiosAlone()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        foreach (var (id, t) in new[] { ("a", 1), ("b", 3), ("c", 1), ("d", 2) })
            db.SaveRxLog(new() { Id = id, RadioId = "r", ReceivedAt = t });
        db.SaveRxLog(new() { Id = "other", RadioId = "other", ReceivedAt = 0 });
        db.TrimRxLog("r", -1);
        Assert.Equal(4, db.GetRxLog("r").Count);
        db.TrimRxLog("r", 3);
        Assert.Equal(new[] { "b", "d", "c" }, db.GetRxLog("r").Select(r => r.Id));
        db.TrimRxLog("r", 0);
        Assert.Empty(db.GetRxLog("r"));
        Assert.Single(db.GetRxLog("other"));
    }

    [Fact]
    public async Task OpeningAChannelRepairsOnlyItsStaleReadFlagsAndPreservesGenuineUnreadCounts()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(new() { RadioId = "r", Idx = 0 });
        db.UpsertChannel(new() { RadioId = "r", Idx = 2 });
        db.SaveMessage(new() { RadioId = "r", ChannelIndex = 0, Id = "stale", ContainsSelfMention = true });
        db.SaveMessage(new() { RadioId = "s", ChannelIndex = 0, Id = "other" });
        db.SaveIncomingChannelMessage(new() { RadioId = "r", ChannelIndex = 2, Id = "waiting", ContainsSelfMention = true });
        Assert.Equal(0, db.OpenChannelForReading("r", 0));
        Assert.Equal(1, db.OpenChannelForReading("r", 2));
        db = new AppDatabase(db.Path);
        Assert.True(db.GetMessage("stale") is { IsRead: true, MentionSeen: true });
        Assert.False(db.GetMessage("other")!.IsRead);
        Assert.False(db.GetMessage("waiting")!.IsRead);
        Assert.True(db.GetChannel("r", 2) is { UnreadCount: 1, UnreadMentions: 1 });
        db.ClearChannelUnread("r", 2);
        Assert.True(db.GetMessage("waiting") is { IsRead: true, MentionSeen: true });
        Assert.True(db.GetChannel("r", 2) is { UnreadCount: 0, UnreadMentions: 0 });
    }

    [Fact]
    public async Task OpeningAChannelWithALegacySurplusKeepsTheNewestUnreadArrivalsAndTheirMentions()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(new() { RadioId = "r", Idx = 1 });
        db.SaveMessage(new() { RadioId = "r", ChannelIndex = 1, Id = "leftover", CreatedAt = 1, SortDate = 90 });
        for (var i = 1; i <= 5; i++)
            db.SaveIncomingChannelMessage(new() { RadioId = "r", ChannelIndex = 1, Id = $"new{i}",
                CreatedAt = 2, SortDate = i, ContainsSelfMention = i == 3 });

        Assert.Equal(5, db.OpenChannelForReading("r", 1));
        Assert.True(db.GetMessage("leftover") is { IsRead: true, MentionSeen: true });
        Assert.True(db.GetChannel("r", 1) is { UnreadCount: 5, UnreadMentions: 1 });
        Assert.Equal(5, db.GetChannelMessages("r", 1, 10).Count(m => !m.IsRead));
        Assert.False(db.GetMessage("new3")!.MentionSeen);
    }

    [Fact]
    public async Task ReopeningAnExistingProfileIndexesUnreadMessagesWithoutChangingHistory()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var version = db.CurrentSchemaVersion;
        // Simulate a profile from before the optional indexes were added.
        using (var c = db.Open())
            c.Execute("DROP INDEX IX_Messages_UnreadChannel; DROP INDEX IX_Messages_UnreadContact;");
        db.SaveMessage(new() { Id = "channel", RadioId = "r", ChannelIndex = 0 });
        db.SaveMessage(new() { Id = "read", RadioId = "r", ChannelIndex = 0, IsRead = true });
        db.SaveMessage(new() { Id = "otherRadio", RadioId = "s", ChannelIndex = 0 });
        db.SaveMessage(new() { Id = "otherChannel", RadioId = "r", ChannelIndex = 1 });
        db.SaveMessage(new() { Id = "direct", RadioId = "r", ContactId = "a" });
        db.SaveMessage(new() { Id = "otherContact", RadioId = "r", ContactId = "b" });

        db = new AppDatabase(db.Path);
        Assert.Equal(version, db.CurrentSchemaVersion);
        using (var c = db.Open())
            Assert.Equal(2, c.ExecuteScalar<int>("""
                SELECT COUNT(*) FROM pragma_index_list('Messages')
                WHERE partial=1 AND name IN ('IX_Messages_UnreadChannel','IX_Messages_UnreadContact')
                """));
        Assert.False(db.GetMessage("channel")!.IsRead);
        db.ClearChannelUnread("r", 0);
        Assert.True(db.GetMessage("channel") is { IsRead: true, MentionSeen: true });
        Assert.False(db.GetMessage("read")!.MentionSeen);
        Assert.False(db.GetMessage("otherRadio")!.IsRead);
        Assert.False(db.GetMessage("otherChannel")!.IsRead);
        Assert.False(db.GetMessage("direct")!.IsRead);
        db.ClearContactUnread("a");
        Assert.True(db.GetMessage("direct") is { IsRead: true, MentionSeen: true });
        Assert.False(db.GetMessage("otherContact")!.IsRead);
    }

    [Fact]
    public async Task VersionThreeUpgradePreservesHistoryPagingEchoesAndRepeatIds()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        for (var i = 0; i < 6; i++)
        {
            db.SaveMessage(new() { RadioId = "r", ContactId = "c", SortDate = i });
            db.SaveMessage(new() { Id = $"m{i}", RadioId = "r", ChannelIndex = 1, Direction = 1, Timestamp = 8, Text = "echo", SortDate = i });
        }
        db.SaveRepeat(new() { MessageId = "m5", RxLogEntryId = "rx" });
        db.UpsertRemoteSession(new() { Id = "room", RadioId = "r", IsRoom = true });
        db.SaveRoomMessage(new() { SessionId = "room", DedupKey = "seen" });
        using (var c = db.Open())
            c.Execute("""
                DROP INDEX IX_Repeats_RxEntry;
                DROP INDEX IX_Messages_Sent;
                DROP INDEX IX_Messages_DmHistory;
                DROP INDEX IX_RoomMessages_Dedup;
                PRAGMA user_version=3;
                """);

        db = new AppDatabase(db.Path);
        Assert.Equal(AppDatabase.SchemaVersion, db.CurrentSchemaVersion);
        using (var c = db.Open())
            Assert.Equal(4, c.ExecuteScalar<int>("""
                SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name IN
                    ('IX_Repeats_RxEntry','IX_Messages_Sent','IX_Messages_DmHistory','IX_RoomMessages_Dedup')
                """));
        Assert.Equal(new long[] { 1, 2 }, db.GetDirectMessages("c", 2, 3).Select(m => m.SortDate));
        Assert.Equal(new long[] { 1, 2 }, db.GetChannelMessages("r", 1, 2, 3).Select(m => m.SortDate));
        Assert.Equal("m5", db.FindSentChannelMessage("r", 1, 8, "echo")?.Id);
        Assert.True(db.RepeatExistsForRxEntry("rx"));
        Assert.False(db.RepeatExistsForRxEntry("missing"));
        Assert.Equal(1, db.IncrementHeardRepeats("m5"));
        Assert.Equal(2, db.IncrementHeardRepeats("m5"));
        Assert.True(db.RoomMessageExists("room", "seen"));
        Assert.False(db.RoomMessageExists("other", "seen"));
    }
}
