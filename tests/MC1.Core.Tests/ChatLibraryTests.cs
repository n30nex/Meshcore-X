using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class ChatLibraryTests
{
    [Fact]
    public async Task LibrarySurvivesRestartAndRejectsStaleChannelActions()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var ch = new ChannelRecord { RadioId = "r", Name = "#ykf", Idx = 2 };
        db.UpsertChannel(ch);
        var m = new MessageRecord { RadioId = "r", ChannelIndex = 2, SenderName = "Pat", ContainsSelfMention = true, Text = "@[Sam] 👋", SortDate = 100 };
        db.SaveMessage(m);
        db.SaveMessage(new() { RadioId = "r", ChannelIndex = 2, SortDate = 100, Direction = 1, ContainsSelfMention = true });
        Assert.True(db.SetChatBookmark("r", "ch:2", ch.Id, m.Id, true));
        Assert.False(db.SetChatBookmark("s", "ch:2", ch.Id, m.Id, true));
        db.SaveQuickReplies("r", ["🚲", "On my way!"]);
        var reopened = new AppDatabase(db.Path);
        Assert.Equal(m.Id, Assert.Single(reopened.ChatInbox("r", false)).Id);
        Assert.Equal(m.Id, Assert.Single(reopened.ChatInbox("r", true)).Id);
        Assert.Equal(2, reopened.ChatMessageDepth("r", "ch:2", m.Id));
        Assert.Equal(0, reopened.ChatMessageDepth("s", "ch:2", m.Id));
        Assert.Empty(reopened.ChatInbox("s", true));
        Assert.Equal(new[] { "🚲", "On my way!" }, reopened.GetQuickReplies("r"));
        Assert.DoesNotContain("🚲", reopened.GetQuickReplies("s"));
        reopened.UpsertChannel(new() { RadioId = "r", Name = "Renamed", Idx = 2 });
        Assert.Equal("Renamed", Assert.Single(reopened.ChatInbox("r", false)).Title);
        Assert.Equal(m.Id, Assert.Single(reopened.ChatInbox("r", false, "RENAMED")).Id);
        var replacement = new ChannelRecord { RadioId = "r", Idx = 2, Name = "Changed" };
        replacement.Secret[0] = 1;
        reopened.UpsertChannel(replacement);
        Assert.Empty(reopened.GetChatBookmarks("r", "ch:2", ch.Id));
        Assert.False(reopened.SetChatBookmark("r", "ch:2", ch.Id, m.Id, true));
        Assert.NotNull(reopened.GetMessage(m.Id));
    }

    [Fact]
    public async Task DirectAndRoomBookmarksPointToTheirOriginalRecords()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var contact = new ContactRecord { RadioId = "r", Name = "Pat", Nickname = "P", PublicKey = new byte[32] };
        var room = new RemoteSessionRecord { RadioId = "r", Name = "Room", IsRoom = true, PublicKey = new byte[32] };
        db.UpsertContact(contact);
        db.UpsertRemoteSession(room);
        var a = new MessageRecord { RadioId = "r", ContactId = contact.Id, Text = "Direct" };
        var b = new RoomMessageRecord { SessionId = room.Id, Text = "Room message", AuthorName = "Sam" };
        db.SaveMessage(a);
        db.SaveRoomMessage(b);
        Assert.True(db.SetChatBookmark("r", "dm:" + contact.Id, "", a.Id, true));
        Assert.True(db.SetChatBookmark("r", "room:" + room.Id, "", b.Id, true));
        Assert.Equal(1, db.ChatMessageDepth("r", "dm:" + contact.Id, a.Id));
        Assert.Equal(1, db.ChatMessageDepth("r", "room:" + room.Id, b.Id));
        var inbox = db.ChatInbox("r", false);
        Assert.Contains(inbox, m => m.Title == "P" && m.Text == a.Text);
        Assert.Contains(inbox, m => m.Title == room.Name && m.Sender == "Sam");
        db.DeleteMessage(a.Id);
        Assert.Empty(db.GetChatBookmarks("r", "dm:" + contact.Id, ""));
        Assert.Equal(b.Id, Assert.Single(db.ChatInbox("r", false)).Id);
        Assert.True(db.SetChatBookmark("r", "room:" + room.Id, "", b.Id, false));
        Assert.Empty(db.ChatInbox("r", false));
    }

    [Fact]
    public async Task MentionsPageAcrossChannelsAndSearchBeforeLimitingResults()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(new() { RadioId = "r", Idx = 0, Name = "Public" });
        db.UpsertChannel(new() { RadioId = "r", Idx = 1, Name = "#yul" });
        for (int i = 0; i < AppDatabase.ChatLibraryPageSize + 3; i++)
            db.SaveMessage(new() { RadioId = "r", ChannelIndex = i % 2, ContainsSelfMention = true,
                SenderName = i == 0 ? "Émile" : "Sam", SortDate = i, Text = "@[Pat] hi" });
        var first = db.ChatInbox("r", true);
        Assert.Equal(AppDatabase.ChatLibraryPageSize + 1, first.Count);
        var second = db.ChatInbox("r", true, offset: AppDatabase.ChatLibraryPageSize);
        Assert.Equal(3, second.Count);
        Assert.Equal(first[^1].Id, second[0].Id);
        Assert.Equal(second[^1].Id, Assert.Single(db.ChatInbox("r", true, "émile")).Id);
        Assert.All(db.ChatInbox("r", true, "#YUL"), m => Assert.Equal(1, int.Parse(m.ChatKey[3..])));
    }

    [Fact]
    public void LocalThreadMarksUncertainLinksAndExcludesUnrelatedMessages()
    {
        var a = new ChatLibraryMessage { Id = "a", ChatKey = "ch:0", Sender = "Pat", Text = "Anyone here?" };
        var b = a with { Id = "b", Sender = "Sam", Text = "Yes", ReplyToId = "a" };
        var c = a with { Id = "c", Sender = "Remy", Text = "@[Sam] thanks", AtMs = 1000 };
        var rows = new[] { a, b, c, c with { Id = "old", AtMs = 1_900_000 },
            c with { Id = "other", ChatKey = "ch:2" }, c with { Id = "multi", Text = "@[Pat] @[Sam]" } };
        var result = ChatThread.Related(rows, "a");
        Assert.Equal(new[] { "a", "b", "c" }, result.Select(m => m.Id));
        Assert.True(result[0].Anchor);
        Assert.False(result[1].Possible);
        Assert.True(result[2].Possible);
        Assert.True(ChatThread.Related(rows, "c")[0].Possible);
        Assert.Empty(ChatThread.Related(rows, "not-found"));
    }
}
