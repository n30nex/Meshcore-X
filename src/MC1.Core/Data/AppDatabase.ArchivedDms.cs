using Dapper;
using MC1.Core.Models;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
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
