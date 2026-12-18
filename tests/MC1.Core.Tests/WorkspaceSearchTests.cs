using MC1.Core.Data;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class WorkspaceSearchTests
{
    [Fact]
    public async Task UsesActiveRadioAndVisibleThreadsOnly()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(new() { RadioId = "a", Id = "relay", Name = "East mast", Nickname = "Écho", PublicKey = [0xab, 0xcd, ..new byte[30]], Type = (int)ContactType.Repeater });
        db.UpsertContact(new() { RadioId = "a", Id = "hidden", Name = "Hidden", PublicKey = new byte[32], IsBlocked = true });
        db.UpsertContact(new() { RadioId = "a", Id = "friend", Name = "Friend", PublicKey = [2, ..new byte[31]] });
        db.UpsertChannel(new() { RadioId = "a", Name = "#ykf", Idx = 2 });
        db.UpsertChannel(new() { RadioId = "b", Name = "#ykf", Idx = 2 });
        db.UpsertRemoteSession(new() { RadioId = "a", Id = "room", Name = "Local room", IsRoom = true, PublicKey = new byte[32] });
        db.SaveRoomMessage(new() { SessionId = "room", AuthorName = "Me", Timestamp = 3, Text = "Test in the room" });
        db.BlockSender("a", "Blocked");
        db.SaveMessage(new() { RadioId = "a", ContactId = "hidden", Text = "test" });
        db.SaveMessage(new() { RadioId = "a", ContactId = "gone", Text = "test" });
        db.SaveMessage(new() { RadioId = "a", ContactId = "friend", Text = "TEST direct", SortDate = 1000 });
        db.SaveMessage(new() { RadioId = "b", ChannelIndex = 2, Text = "test other radio" });
        db.SaveMessage(new() { RadioId = "a", ChannelIndex = 2, Text = "test", SenderName = "blocked" });
        db.SaveMessage(new() { RadioId = "a", ChannelIndex = 2, Text = "At 75%_signal", SenderName = "Test", SortDate = 2000 });
        Assert.Equal(new[] { "room:room", "ch:2", "dm:friend" }, db.SearchWorkspace("a", "test").Select(h => h.Key));
        Assert.Equal("ch:2", Assert.Single(db.SearchWorkspace("a", "%_")).Key);
        Assert.Equal(WorkspaceKind.Channel, Assert.Single(db.SearchWorkspace("a", "#YKF")).Kind);
        Assert.Equal("relay", Assert.Single(db.SearchWorkspace("a", "east mast")).Key);
        Assert.Equal(WorkspaceKind.Repeater, Assert.Single(db.SearchWorkspace("a", "écho")).Kind);
        Assert.Equal("relay", Assert.Single(db.SearchWorkspace("a", "abcd")).Key);
        Assert.Empty(db.SearchWorkspace("a", "hidden"));
        Assert.Empty(db.SearchWorkspace("a", " "));
        Assert.Throws<OperationCanceledException>(() => db.SearchWorkspace("a", "test", new CancellationToken(true)));
    }

    [Fact]
    public async Task SearchBoundsArePerChatAndUseStableTieOrder()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertChannel(new() { RadioId = "a", Name = "Public", Idx = 0 });
        for (int i = 0; i < 17; i++)
            db.SaveMessage(new() { RadioId = "a", Id = i.ToString(), ChannelIndex = 0, SortDate = 100, Text = "Hello" });
        var hits = db.SearchWorkspace("a", "hello");
        Assert.Equal(12, hits.Count);
        Assert.Equal("16", hits.First().MessageId);
        Assert.Equal("5", hits.Last().MessageId);
    }
}
