using Dapper;
using MC1.Core.Models;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    // A saved identity can have the same name and channel slots as the connected one.
    // Keep every join scoped to the requested radio and never load attachments or keys.
    public IReadOnlyList<ChatPreview> GetRadioHistory(string radioId)
    {
        var blocked = GetBlockedSenders(radioId).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        return c.Query<ChatPreview>("""
            SELECT CASE WHEN m.ContactId IS NULL THEN 'ch:' || m.ChannelIndex ELSE 'dm:' || m.ContactId END AS Key,
                   m.Text, m.SenderName, m.Direction=1 AS IsOutgoing, m.SortDate
            FROM Messages m
            WHERE m.RadioId=@radioId AND (m.ChannelIndex IS NOT NULL OR m.ContactId IS NOT NULL)
              AND NOT EXISTS (SELECT 1 FROM Contacts d WHERE d.Id=m.ContactId AND d.RadioId=@radioId AND d.IsBlocked=1)
            UNION ALL
            SELECT 'room:' || r.Id, m.Text, m.AuthorName, m.IsFromSelf, m.Timestamp * 1000
            FROM RemoteSessions r JOIN RoomMessages m ON m.SessionId=r.Id
            WHERE r.RadioId=@radioId AND r.IsRoom=1
            ORDER BY SortDate DESC LIMIT @depth
            """, new { radioId, depth = WorkspaceHistoryDepth })
            .Where(m => m.SenderName is null || !blocked.Contains(m.SenderName)).ToArray();
    }

    private const string DmHistory = """
        FROM Messages WHERE RadioId = @radioId AND ChannelIndex IS NULL AND ContactId IS NOT NULL
        """;

    public bool HasArchivedDms(string radioId)
    {
        using var c = Open();
        // The chat list needs this flag on every refresh. Probe Contacts once per distinct DM thread.
        return c.ExecuteScalar<bool>($"""
            SELECT EXISTS(
                SELECT 1 FROM (SELECT DISTINCT ContactId {DmHistory}) m
                WHERE NOT EXISTS (SELECT 1 FROM Contacts c WHERE c.RadioId = @radioId AND c.Id = m.ContactId))
            """, new { radioId });
    }

    /// <summary>Read-only archive of DMs whose original contact record is absent on this radio.</summary>
    public IReadOnlyList<MessageRecord> GetArchivedDms(string radioId)
    {
        using var c = Open();
        return c.Query<MessageRecord>($"""
            SELECT Id, RadioId, ContactId, SortDate, Direction, Text
            {DmHistory}
              AND NOT EXISTS (SELECT 1 FROM Contacts c WHERE c.RadioId = @radioId AND c.Id = Messages.ContactId)
            ORDER BY ContactId, SortDate, Id
            """, new { radioId }).AsList();
    }
}
