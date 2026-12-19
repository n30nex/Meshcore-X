using Dapper;
using MC1.Core.Services;
using MC1.Windows.ViewModels;
using Microsoft.Data.Sqlite;

internal static partial class PerformanceChecks
{
    private static void CheckDesktopLoad(MeshApp app)
    {
        const string id = "busy";
        app.Db.UpsertRadio(new() { Id = id, Name = "Busy", PublicKey = [1, .. new byte[31]] });
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = app.Db.Path }.ToString());
        connection.Open();
        connection.Execute("""
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<350)
            INSERT INTO Contacts(Id, RadioId, PublicKey, Name, DraftText, UnreadCount, IsBlocked)
            SELECT 'n'||i, 'busy', CAST(printf('%032d', i) AS BLOB), 'Hill '||i,
                   CASE WHEN i=11 THEN 'Draft' END, i=12, i=13 FROM n;
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<4)
            INSERT INTO Channels(Id, RadioId, Idx, Name, Secret)
            SELECT 'slot'||i, 'busy', i, 'Group '||i, zeroblob(16) FROM n;
            WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<5000)
            INSERT INTO Messages(Id, RadioId, ChannelIndex, Text, SenderName, SortDate)
            SELECT 'group'||Idx||'-'||i, 'busy', Idx, 'Weather report '||i, 'Maple', 1700000000000+10*i+Idx
            FROM Channels CROSS JOIN n WHERE RadioId='busy';
            INSERT INTO Messages(Id, RadioId, ContactId, Text, SortDate)
            SELECT 'dm-'||Id, RadioId, Id, 'Hello', 1700000000000 FROM Contacts
            WHERE RadioId='busy' AND (CAST(substr(Id,2) AS INTEGER)<=10 OR Id='n13');
            """);
        app.SetOfflineRadio(id);
        var chats = new ChatsViewModel(null!);
        chats.Reload();
        Check(chats.Conversations.Count == 16 && chats.TotalUnread == 1 &&
              !chats.Conversations.Any(c => c.Key == "dm:n13"), "Include drafts and unread chats but exclude blocked contacts");
        var original = chats.Conversations.Single(c => c.Key == "ch:4");
        int events = 0;
        chats.ListRows.CollectionChanged += (_, _) => events++;
        chats.Conversations.CollectionChanged += (_, _) => events++;
        Measure("Refresh chat list (350 contacts, 4 channels)", chats.Reload);
        Console.WriteLine($"Chat list collection changes across 29 identical reloads: {events}");
        Check(events == 0, "Unchanged chats must not reset the sidebar");
        connection.Execute("UPDATE Contacts SET IsPinned=1, UnreadCount=3 WHERE Id='n5'");
        chats.Reload();
        Check(chats.Conversations[0].Key == "dm:n5" && chats.TotalUnread == 4 &&
              chats.ListRows.OfType<ChatSectionHeader>().First().Group == ChatFilter.All,
            "Changed chat moves to pins with updated unread count");
        Check(ReferenceEquals(original, chats.Conversations.Single(c => c.Key == "ch:4")), "Unrelated rows keep their identities");
        chats.Filter = ChatFilter.Unread;
        Check(chats.Conversations.Count == 2 && chats.ListRows.OfType<ChatSectionHeader>().Count() == 2, "Filter pinned and direct");
        chats.Filter = ChatFilter.All;
        chats.ToggleSectionCommand.Execute(chats.ListRows.OfType<ChatSectionHeader>().Single(h => h.Group == ChatFilter.Direct));
        Check(chats.Conversations.Count == 5, "Collapsing direct keeps the pinned chat");
        connection.Execute("DELETE FROM Contacts WHERE Id='n5'");
        chats.Reload();
        Check(chats.Conversations.Count == 4 && chats.HasArchivedDms, "Archived DM exits the visible list");
        Measure("Search 20,000 channel messages (absent)", () =>
            Check(app.Db.SearchWorkspace(id, "impossible-match").Count == 0, "No unexpected search hits"));
        Measure("Search 20,000 channel messages (common)", () =>
        {
            var hits = app.Db.SearchWorkspace(id, "weather");
            Check(hits.Count == 12 && hits[0].MessageId == "group4-5000" &&
                  hits[^1].MessageId == "group1-4998", "Search order across channels");
        });
    }
}
