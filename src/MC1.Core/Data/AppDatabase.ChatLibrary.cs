using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using Microsoft.Data.Sqlite;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    // Bookmarks point to local records. Never keep a second copy of text, media or channel keys.
    private static void EnsureChatLibrary(SqliteConnection db) => db.Execute("""
        CREATE TABLE IF NOT EXISTS ChatBookmarks(
            RadioId TEXT NOT NULL, ChatKey TEXT NOT NULL, ChannelId TEXT NOT NULL,
            MessageId TEXT NOT NULL, SavedAt INTEGER NOT NULL,
            PRIMARY KEY(RadioId, ChatKey, ChannelId, MessageId));
        CREATE INDEX IF NOT EXISTS IX_ChatBookmarks_Message ON ChatBookmarks(MessageId);
        CREATE INDEX IF NOT EXISTS IX_ChatBookmarks_Saved ON ChatBookmarks(RadioId, SavedAt DESC, MessageId DESC);
        CREATE TABLE IF NOT EXISTS ChatQuickReplies(
            RadioId TEXT PRIMARY KEY, Replies TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS IX_Messages_Mentions ON Messages(RadioId, SortDate DESC)
            WHERE ContainsSelfMention=1 AND Direction=0 AND ChannelIndex IS NOT NULL;
        CREATE TRIGGER IF NOT EXISTS ChatBookmarkMessageRemoved AFTER DELETE ON Messages
        BEGIN
            DELETE FROM ChatBookmarks WHERE MessageId=OLD.Id AND RadioId=OLD.RadioId;
        END;
        CREATE TRIGGER IF NOT EXISTS ChatBookmarkRoomMessageRemoved AFTER DELETE ON RoomMessages
        BEGIN
            DELETE FROM ChatBookmarks WHERE MessageId=OLD.Id AND ChatKey='room:' || OLD.SessionId;
        END;
        CREATE TRIGGER IF NOT EXISTS ChatBookmarkChannelReplaced AFTER UPDATE OF Id ON Channels
        WHEN OLD.Id != NEW.Id
        BEGIN
            DELETE FROM ChatBookmarks WHERE RadioId=OLD.RadioId AND ChatKey='ch:' || OLD.Idx AND ChannelId=OLD.Id;
        END;
        CREATE TRIGGER IF NOT EXISTS ChatBookmarkChannelRemoved AFTER DELETE ON Channels
        BEGIN
            DELETE FROM ChatBookmarks WHERE RadioId=OLD.RadioId AND ChatKey='ch:' || OLD.Idx AND ChannelId=OLD.Id;
        END;
        """);

    public HashSet<string> GetChatBookmarks(string radio, string key, string channelId)
    {
        using var db = Open();
        return db.Query<string>("""
            SELECT MessageId FROM ChatBookmarks WHERE RadioId=@radio AND ChatKey=@key AND ChannelId=@channelId
            """, new { radio, key, channelId }).ToHashSet(StringComparer.Ordinal);
    }

    public bool SetChatBookmark(string radio, string key, string channelId, string message, bool save)
    {
        using var db = Open();
        var args = new { radio, key, channelId, message, now = Time.Now() };
        if (!save)
        {
            db.Execute("""
                DELETE FROM ChatBookmarks WHERE RadioId=@radio AND ChatKey=@key
                AND ChannelId=@channelId AND MessageId=@message
                """, args);
            return true;
        }

        // A context menu can outlive its row, conversation, or the channel occupying this slot.
        return db.Execute("""
            INSERT OR REPLACE INTO ChatBookmarks(RadioId,ChatKey,ChannelId,MessageId,SavedAt)
            SELECT @radio,@key,@channelId,@message,@now
            WHERE EXISTS (
                SELECT 1 FROM Messages m JOIN Channels ch ON ch.RadioId=m.RadioId AND ch.Idx=m.ChannelIndex
                WHERE m.RadioId=@radio AND m.Id=@message AND ch.Id=@channelId AND @key='ch:' || ch.Idx
                UNION ALL
                SELECT 1 FROM Messages m JOIN Contacts c ON c.Id=m.ContactId AND c.RadioId=m.RadioId
                WHERE m.RadioId=@radio AND m.Id=@message AND c.IsBlocked=0 AND @channelId='' AND @key='dm:' || c.Id
                UNION ALL
                SELECT 1 FROM RoomMessages m JOIN RemoteSessions s ON s.Id=m.SessionId
                WHERE s.RadioId=@radio AND s.IsRoom=1 AND m.Id=@message AND @channelId='' AND @key='room:' || s.Id
            )
            """, args) == 1;
    }

    public const int ChatLibraryPageSize = 100;

    // Select one extra row to enable Next without an unbounded result or a COUNT scan.
    public IReadOnlyList<ChatLibraryMessage> ChatInbox(string radio, bool mentions, string query = "",
        int offset = 0, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var blocked = GetBlockedSenders(radio).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var db = Open();
        const string mentionsSql = """
            SELECT 'ch:' || ch.Idx AS ChatKey, ch.Id AS ChannelId, ch.Name AS Title, m.Id, m.Text,
                   m.SenderName AS Sender, m.SortDate AS AtMs, m.IsRead, 0 AS Outgoing, m.rowid AS Tie
            FROM Messages m JOIN Channels ch ON ch.RadioId=m.RadioId AND ch.Idx=m.ChannelIndex
            WHERE m.RadioId=@radio AND m.ContainsSelfMention=1 AND m.Direction=0 AND m.ChannelIndex IS NOT NULL
            """;
        const string savedSql = """
            SELECT b.ChatKey,b.ChannelId,COALESCE(NULLIF(c.Nickname,''), c.Name, ch.Name) AS Title,
                   m.Id,m.Text,m.SenderName AS Sender,m.SortDate AS AtMs,m.Direction AS Outgoing,m.IsRead,b.SavedAt
            FROM ChatBookmarks b JOIN Messages m ON b.MessageId=m.Id AND b.RadioId=m.RadioId
            LEFT JOIN Channels ch ON ch.RadioId=b.RadioId AND ch.Idx=m.ChannelIndex AND ch.Id=b.ChannelId
            LEFT JOIN Contacts c ON c.RadioId=b.RadioId AND c.Id=m.ContactId AND c.IsBlocked=0
            WHERE b.RadioId=@radio AND (b.ChatKey='ch:' || ch.Idx OR b.ChatKey='dm:' || c.Id)
            UNION ALL
            SELECT b.ChatKey,b.ChannelId,s.Name,m.Id,m.Text,m.AuthorName,m.Timestamp*1000,m.IsFromSelf,1,b.SavedAt
            FROM ChatBookmarks b JOIN RoomMessages m ON m.Id=b.MessageId AND b.ChatKey='room:' || m.SessionId
            JOIN RemoteSessions s ON s.Id=m.SessionId AND s.RadioId=b.RadioId AND s.IsRoom=1
            WHERE b.RadioId=@radio
            """;
        var sql = "SELECT * FROM (" + (mentions ? mentionsSql : savedSql) + ")";
        if (query.Length > 0 || blocked.Count != 0)
        {
            // SQLite NOCASE only handles ASCII. Preserve accented names and
            // filter blocked senders before applying the page boundary.
            db.CreateFunction("library_match", (string? title, string? sender, string? text, long outgoing) =>
                !token.IsCancellationRequested && ((outgoing != 0 || sender == null || !blocked.Contains(sender)) &&
                    (query.Length == 0 || title?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                     sender?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                     text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)));
            sql += " WHERE library_match(Title, Sender, Text, Outgoing)";
        }
        sql += mentions ? " ORDER BY AtMs DESC, Tie DESC" : " ORDER BY SavedAt DESC, Id DESC";
        var rows = db.Query<ChatLibraryMessage>(sql + " LIMIT @take OFFSET @offset",
            new { radio, offset, take = ChatLibraryPageSize + 1 }).AsList();
        token.ThrowIfCancellationRequested();
        return rows;
    }

    // Keep the same newest-first ordering as each conversation query. Seeking a
    // saved message should not deserialize thousands of message bodies or paths.
    public int ChatMessageDepth(string radio, string key, string messageId)
    {
        var (kind, id) = key.Split(':', 2) is [var prefix, var value] ? (prefix, value) : ("", "");
        int slot = -1;
        var sql = kind switch
        {
            "ch" when int.TryParse(id, out slot) => """
                SELECT Id FROM Messages WHERE RadioId=@radio AND ChannelIndex=@slot
                ORDER BY SortDate DESC, rowid DESC LIMIT @limit
                """,
            "dm" => """
                SELECT Id FROM Messages WHERE RadioId=@radio AND ContactId=@id
                ORDER BY SortDate DESC, rowid DESC LIMIT @limit
                """,
            "room" => """
                SELECT Id FROM RoomMessages WHERE SessionId=@id AND EXISTS (
                    SELECT 1 FROM RemoteSessions WHERE Id=@id AND RadioId=@radio)
                ORDER BY Timestamp DESC, CreatedAt DESC LIMIT @limit
                """,
            _ => null
        };
        if (sql == null) return 0;
        using var db = Open();
        int depth = 0;
        var args = new { radio, slot, id, limit = WorkspaceHistoryDepth };
        foreach (var item in db.Query<string>(sql, args, buffered: false))
        {
            depth++;
            if (item == messageId) return depth;
        }
        return 0;
    }

    public string[] GetQuickReplies(string radio)
    {
        using var db = Open();
        var text = db.QuerySingleOrDefault<string>("SELECT Replies FROM ChatQuickReplies WHERE RadioId=@radio", new { radio });
        return text == null ? ["Copy, thanks!", "Loud and clear.", "On my way."] : text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    public void SaveQuickReplies(string radio, string[] lines)
    {
        using var db = Open();
        db.Execute("INSERT OR REPLACE INTO ChatQuickReplies(RadioId,Replies) VALUES(@radio,@text)",
            new { radio, text = string.Join('\n', lines) });
    }
}

public sealed record ChatLibraryMessage
{
    public string ChatKey { get; init; } = "";
    public string ChannelId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Id { get; init; } = "";
    public string Text { get; init; } = "";
    public string? Sender { get; init; }
    public long AtMs { get; init; }
    public bool Outgoing { get; init; }
    public bool IsRead { get; init; }
    public string? ReplyToId { get; init; }
    public bool Anchor { get; init; }
    public bool Possible { get; init; }
}
