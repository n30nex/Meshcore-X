using Dapper;
using MC1.Core.Models;
using MC1.Core.Utilities;
using Microsoft.Data.Sqlite;

namespace MC1.Core.Data;

/// <summary>Result of <see cref="AppDatabase.AdmitReaction"/>: the parent's summary after the write.</summary>
public sealed record ReactionAdmission(string MessageId, string? Summary, bool Inserted);

/// <summary>Only the fields displayed in the conversation list. SortDate is in milliseconds for all chat types.</summary>
public sealed class ChatPreview
{
    public string Key { get; init; } = "";
    public string Text { get; init; } = "";
    public string? SenderName { get; init; }
    public bool IsOutgoing { get; init; }
    public long SortDate { get; init; }
    public DateTimeOffset Date => Time.FromMs(SortDate);
}

public sealed partial class AppDatabase
{
    /// <summary>The newest schema this build knows (PRAGMA user_version).</summary>
    public const int SchemaVersion = 5;

    /// <summary>Reactions counted in a message's summary (the most recent ones), like the iPhone app.</summary>
    public const int ReactionSummaryRowLimit = 100;

    /// <summary>The database's schema version (for diagnostics and tests).</summary>
    public int CurrentSchemaVersion
    {
        get
        {
            using var c = Open();
            return (int)c.ExecuteScalar<long>("PRAGMA user_version;");
        }
    }

    /// <summary>
    /// Brings an existing database up to <see cref="SchemaVersion"/>. Each step runs once, in one transaction with its
    /// version bump, so an interrupted upgrade is repeated as a whole on the next start. Columns are added only when
    /// missing, so a step never fails on a database that already has them.
    /// </summary>
    private static void Migrate(SqliteConnection c, long version)
    {
        if (version < 2) Step(c, 2, tx =>
        {
            // Chat pins live on this PC, separate from the radio's favourite flag.
            EnsureColumn(c, tx, "Contacts", "IsPinned", "INTEGER DEFAULT 0");
            EnsureColumn(c, tx, "Channels", "IsPinned", "INTEGER DEFAULT 0");
            EnsureColumn(c, tx, "RemoteSessions", "IsPinned", "INTEGER DEFAULT 0");
            // Unsent room text is kept like DM and channel drafts.
            EnsureColumn(c, tx, "RemoteSessions", "DraftText", "TEXT");
            // One-time copy (like the iPhone app): contacts that are favourites now start pinned. A favourite set
            // after this stays unpinned; the step's version bump records that the copy was made.
            c.Execute("UPDATE Contacts SET IsPinned=1 WHERE (Flags & @fav) <> 0", new { fav = (int)MeshCore.ContactFlags.Favorite }, tx);
        });
        if (version < 3) Step(c, 3, tx =>
        {
            // Messages hidden by a filter rule ("Recently blocked"); kept on this PC only, never in backups.
            c.Execute("""
                CREATE TABLE IF NOT EXISTS RecentlyBlocked(
                    Id TEXT PRIMARY KEY, RadioId TEXT NOT NULL, RadioName TEXT, ConversationKey TEXT NOT NULL, ConversationName TEXT,
                    Sender TEXT, Body TEXT NOT NULL DEFAULT '', ArrivedAt INTEGER DEFAULT 0, RulePhrase TEXT NOT NULL DEFAULT '',
                    RuleLookIn INTEGER DEFAULT 0, RuleMatch INTEGER DEFAULT 0, DedupKey TEXT NOT NULL DEFAULT '');
                CREATE INDEX IF NOT EXISTS IX_RecentlyBlocked_Arrived ON RecentlyBlocked(ArrivedAt);
                CREATE UNIQUE INDEX IF NOT EXISTS IX_RecentlyBlocked_Dedup ON RecentlyBlocked(RadioId, ConversationKey, DedupKey);
                """, transaction: tx);
        });
        if (version < 4) Step(c, 4, tx =>
        {
            // Every decoded channel packet checks its RX entry. Keep old repeat rows without an RX ID out of the index.
            c.Execute("""
                CREATE INDEX IF NOT EXISTS IX_Repeats_RxEntry ON MessageRepeats(RxLogEntryId) WHERE RxLogEntryId IS NOT NULL;
                CREATE INDEX IF NOT EXISTS IX_Messages_Sent ON Messages(RadioId, ChannelIndex, Timestamp, SortDate) WHERE Direction=1;
                CREATE INDEX IF NOT EXISTS IX_Messages_DmHistory ON Messages(RadioId, ContactId) WHERE ChannelIndex IS NULL AND ContactId IS NOT NULL;
                CREATE INDEX IF NOT EXISTS IX_RoomMessages_Dedup ON RoomMessages(SessionId, DedupKey) WHERE DedupKey IS NOT NULL;
                """, transaction: tx);
        });
        if (version < 5) Step(c, 5, tx => c.Execute("""
            CREATE TABLE IF NOT EXISTS CoverageSessions(
                Id INTEGER PRIMARY KEY AUTOINCREMENT, RadioId TEXT NOT NULL REFERENCES Radios(Id) ON DELETE CASCADE,
                Started INTEGER NOT NULL, Samples INTEGER NOT NULL, Gaps INTEGER NOT NULL, Readings TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_CoverageSessions_Radio ON CoverageSessions(RadioId, Id);
            """, transaction: tx));
    }

    private static void Step(SqliteConnection c, int toVersion, Action<SqliteTransaction> apply)
    {
        using var tx = c.BeginTransaction();
        apply(tx);
        c.Execute($"PRAGMA user_version={toVersion};", transaction: tx);
        tx.Commit();
    }

    private static void EnsureColumn(SqliteConnection c, SqliteTransaction tx, string table, string column, string definition)
    {
        var columns = c.Query<string>($"SELECT name FROM pragma_table_info('{table}')", transaction: tx);
        if (columns.Contains(column, StringComparer.OrdinalIgnoreCase)) return;
        c.Execute($"ALTER TABLE {table} ADD COLUMN {column} {definition}", transaction: tx);
    }

    /// <summary>
    /// Seek the latest row for each visible conversation, avoiding a history-wide GROUP BY, image blobs and
    /// separate queries per room. Archived DMs remain available through GetArchivedDms.
    /// </summary>
    public IReadOnlyDictionary<string, ChatPreview> GetChatPreviews(string radioId)
    {
        using var c = Open();
        return c.Query<ChatPreview>("""
            SELECT 'dm:' || d.Id AS Key, m.Text, m.SenderName, m.Direction=1 AS IsOutgoing, m.SortDate
            FROM Contacts d JOIN Messages m ON m.rowid = (
                SELECT rowid FROM Messages WHERE ContactId=d.Id AND RadioId=@radioId
                ORDER BY SortDate DESC, rowid DESC LIMIT 1)
            WHERE d.RadioId=@radioId AND d.IsBlocked=0
            UNION ALL
            SELECT 'ch:' || ch.Idx, m.Text, m.SenderName, m.Direction=1, m.SortDate
            FROM Channels ch JOIN Messages m ON m.rowid = (
                SELECT rowid FROM Messages WHERE RadioId=@radioId AND ChannelIndex=ch.Idx AND ContactId IS NULL
                ORDER BY SortDate DESC, rowid DESC LIMIT 1)
            WHERE ch.RadioId=@radioId
            UNION ALL
            SELECT 'room:' || r.Id, m.Text, m.AuthorName, m.IsFromSelf, m.Timestamp * 1000
            FROM RemoteSessions r JOIN RoomMessages m ON m.rowid = (
                SELECT rowid FROM RoomMessages WHERE SessionId=r.Id
                ORDER BY Timestamp DESC, CreatedAt DESC, rowid DESC LIMIT 1)
            WHERE r.RadioId=@radioId AND r.IsRoom=1
            """, new { radioId }).ToDictionary(p => p.Key);
    }

    /// <summary>Only load contacts with an actual chat, unread count or saved draft.
    /// The indexed existence probe also works for imported chats with no LastMessageAt.</summary>
    public IReadOnlyList<ContactRecord> GetChatContacts(string radioId)
    {
        using var c = Open();
        // Avoid a scan of all channel messages for this radio for every contact.
        return c.Query<ContactRecord>("""
            SELECT d.* FROM Contacts d
            WHERE d.RadioId = @radioId AND d.IsBlocked = 0
              AND (d.UnreadCount <> 0 OR d.DraftText IS NOT NULL OR EXISTS (
                  SELECT 1 FROM Messages m INDEXED BY IX_Messages_Contact
                  WHERE m.ContactId = d.Id AND m.RadioId = @radioId))
            ORDER BY d.Name COLLATE NOCASE
            """, new { radioId }).AsList();
    }

    // MARK: Chat pins (this PC only; not the radio's favourite flag)

    public bool SetContactPinned(string contactId, bool pinned)
    {
        using var c = Open();
        return c.Execute("UPDATE Contacts SET IsPinned=@pinned WHERE Id=@contactId", new { contactId, pinned }) > 0;
    }

    public bool SetChannelPinned(string radioId, int idx, bool pinned)
    {
        using var c = Open();
        return c.Execute("UPDATE Channels SET IsPinned=@pinned WHERE RadioId=@radioId AND Idx=@idx", new { radioId, idx, pinned }) > 0;
    }

    public bool SetRemoteSessionPinned(string sessionId, bool pinned)
    {
        using var c = Open();
        return c.Execute("UPDATE RemoteSessions SET IsPinned=@pinned WHERE Id=@sessionId", new { sessionId, pinned }) > 0;
    }

    // MARK: Marked unread (the chat shows as unread until it is opened)

    public bool MarkContactUnread(string contactId)
    {
        using var c = Open();
        return c.Execute("UPDATE Contacts SET UnreadCount=MAX(UnreadCount, 1) WHERE Id=@contactId", new { contactId }) > 0;
    }

    public bool MarkChannelUnread(string radioId, int idx)
    {
        using var c = Open();
        return c.Execute("UPDATE Channels SET UnreadCount=MAX(UnreadCount, 1) WHERE RadioId=@radioId AND Idx=@idx", new { radioId, idx }) > 0;
    }

    public bool MarkRoomUnread(string sessionId)
    {
        using var c = Open();
        return c.Execute("UPDATE RemoteSessions SET UnreadCount=MAX(UnreadCount, 1) WHERE Id=@sessionId", new { sessionId }) > 0;
    }

    // MARK: Single-field updates (so an older copy of the row can't put back other fields)

    public void SetContactNotificationLevel(string contactId, NotificationLevel level)
    {
        using var c = Open();
        c.Execute("UPDATE Contacts SET NotificationLevel=@level WHERE Id=@contactId", new { contactId, level = (int)level });
    }

    public void SetChannelNotificationLevel(string radioId, int idx, NotificationLevel level)
    {
        using var c = Open();
        c.Execute("UPDATE Channels SET NotificationLevel=@level WHERE RadioId=@radioId AND Idx=@idx", new { radioId, idx, level = (int)level });
    }

    public void SetChannelFloodScope(string radioId, int idx, string? scope)
    {
        using var c = Open();
        c.Execute("UPDATE Channels SET FloodScope=@scope WHERE RadioId=@radioId AND Idx=@idx", new { radioId, idx, scope });
    }

    public void SetRemoteSessionNotificationLevel(string sessionId, NotificationLevel level)
    {
        using var c = Open();
        c.Execute("UPDATE RemoteSessions SET NotificationLevel=@level WHERE Id=@sessionId", new { sessionId, level = (int)level });
    }

    public void SetRoomDraft(string sessionId, string? draft)
    {
        using var c = Open();
        c.Execute("UPDATE RemoteSessions SET DraftText=@draft WHERE Id=@sessionId", new { sessionId, draft });
    }

    // MARK: Reactions

    /// <summary>
    /// Saves a reaction (unless that sender already sent that emoji) and writes the parent's summary from the rows as
    /// they are now, in one transaction. Null when the message is gone (deleted meanwhile).
    /// </summary>
    public ReactionAdmission? AdmitReaction(ReactionRecord r)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        if (c.ExecuteScalar<long>("SELECT COUNT(*) FROM Messages WHERE Id=@MessageId", r, tx) == 0) return null;
        var inserted = c.ExecuteScalar<long>("SELECT COUNT(*) FROM Reactions WHERE MessageId=@MessageId AND SenderName=@SenderName AND Emoji=@Emoji", r, tx) == 0;
        if (inserted)
            c.Execute("""
                INSERT INTO Reactions(Id,MessageId,RadioId,Emoji,SenderName,MessageHash,RawText,ContactId,ChannelIndex,ReceivedAt,IsOutgoing)
                VALUES(@Id,@MessageId,@RadioId,@Emoji,@SenderName,@MessageHash,@RawText,@ContactId,@ChannelIndex,@ReceivedAt,@IsOutgoing)
                """, r, tx);
        var rows = c.Query<ReactionRecord>(
            "SELECT Emoji, ReceivedAt FROM Reactions WHERE MessageId=@MessageId ORDER BY ReceivedAt DESC LIMIT @limit",
            new { r.MessageId, limit = ReactionSummaryRowLimit }, tx).AsList();
        var summary = ReactionParser.BuildSummary(rows.Select(x => (x.Emoji, x.ReceivedAt)));
        var stored = summary.Length == 0 ? null : summary;
        c.Execute("UPDATE Messages SET ReactionSummary=@stored WHERE Id=@MessageId", new { stored, r.MessageId }, tx);
        tx.Commit();
        return new ReactionAdmission(r.MessageId, stored, inserted);
    }
}
