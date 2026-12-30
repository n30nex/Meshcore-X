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
    public async Task NamelessContactAndPartialImportUseOnlyAvailableKeyPrefix()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(new() { Id = "full", RadioId = "a", Name = " ", PublicKey = [0xDE, 0xAD, 0xBE, 0xEF, 0xAB] });
        db.UpsertContact(new() { Id = "partial", RadioId = "a", Name = "", PublicKey = [0xCA, 0xFE] });
        Assert.Equal("DEADBEEF", Assert.Single(db.SearchWorkspace("a", "deadbe")).Title.ToUpperInvariant());
        Assert.Equal("CAFE", Assert.Single(db.SearchWorkspace("a", "cafe")).Title.ToUpperInvariant());
        Assert.Empty(db.SearchWorkspace("a", "unrelated"));
    }

    [Fact]
    public async Task LiteralSearchMatchesOrdinalResultsForBodyAndSender()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertChannel(new() { RadioId = "a", Name = "Public", Idx = 0 });
        (string Text, string? Name)[] lines =
        [
            ("ABC", null), ("hey %_!", "Plain"), ("🚲 après ABC", "éCHO"),
            ("link", "aBc"), ("Ykf", "Mixed 🛰"), ("One\\Two", "name"), ("turn #1", "x"),
            (new string('z', 270), null), ("!LOW_100%", "Call!"), ("start\0after", "escape_%"),
            (new string('!', 270), "bang"), ("a!%b", "mix!_")
        ];
        for (int i = 0; i < lines.Length; i++)
            db.SaveMessage(new() { RadioId = "a", Id = i.ToString(), ChannelIndex = 0,
                SortDate = 100 + i, Text = lines[i].Text, SenderName = lines[i].Name });
        foreach (var q in new[] { "abc", "%_", "écho", "🚲", "plain", "One\\Two", "#1",
                                  "🛰", new string('Z', 260), "absent", "%", "_", "!", "!low_100%",
                                  new string('!', 256), "!%", "!_", "after", "start\0after" })
        {
            var expected = Enumerable.Range(0, lines.Length).Reverse()
                .Where(i => lines[i].Text.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            lines[i].Name?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                .Select(i => i.ToString());
            Assert.Equal(expected, db.SearchWorkspace("a", q)
                .Where(h => h.Kind == WorkspaceKind.Message).Select(h => h.MessageId));
        }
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

    [Fact]
    public async Task NewerMatchesInLaterChatsDisplaceOlderResults()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertChannel(new() { RadioId = "a", Name = "Public", Idx = 0 });
        db.UpsertChannel(new() { RadioId = "a", Name = "#ykf", Idx = 1 });
        for (int i = 0; i < 28; i++)
            db.SaveMessage(new() { RadioId = "a", Id = i.ToString(), ChannelIndex = i % 2,
                SortDate = i + 100, Text = i % 2 == 0 ? "École" : "Tonight", SenderName = i % 2 == 0 ? null : "École" });

        var hits = db.SearchWorkspace("a", "éCOLE");
        Assert.Equal(Enumerable.Range(16, 12).Reverse().Select(i => i.ToString()), hits.Select(h => h.MessageId));
        Assert.Equal("École · Tonight", hits[0].Preview);
        Assert.Equal("École", hits[1].Preview);
    }

    [Fact]
    public async Task HistoryLimitAppliesBeforeFilteringAndSeparatelyForEachChat()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertChannel(new() { RadioId = "a", Name = "Public", Idx = 0 });
        db.UpsertChannel(new() { RadioId = "a", Name = "#ykf", Idx = 1 });
        using (var connection = db.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                WITH RECURSIVE seq(n) AS (VALUES(0) UNION ALL SELECT n+1 FROM seq WHERE n < @depth)
                INSERT INTO Messages(Id, RadioId, ChannelIndex, SortDate, Text)
                SELECT 'public-' || n, 'a', 0, 100+n, CASE WHEN n<2 THEN 'Needle' ELSE 'Noise' END
                FROM seq
                """;
            command.Parameters.AddWithValue("@depth", AppDatabase.WorkspaceHistoryDepth);
            command.ExecuteNonQuery();
        }
        db.SaveMessage(new() { RadioId = "a", Id = "ykf", ChannelIndex = 1, SortDate = 1, Text = "Needle" });
        Assert.Equal(new[] { "public-1", "ykf" }, db.SearchWorkspace("a", "needle").Select(h => h.MessageId));
    }
}
