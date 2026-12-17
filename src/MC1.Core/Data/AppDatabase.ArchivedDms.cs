using Dapper;
using MC1.Core.Models;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    private const string ArchivedDmFilter = """
        FROM Messages m
        WHERE m.RadioId = @radioId AND m.ChannelIndex IS NULL AND m.ContactId IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM Contacts c WHERE c.RadioId = m.RadioId AND c.Id = m.ContactId)
        """;

    public bool HasArchivedDms(string radioId)
    {
        using var c = Open();
        return c.ExecuteScalar<long>($"SELECT EXISTS(SELECT 1 {ArchivedDmFilter})", new { radioId }) != 0;
    }

    /// <summary>Read-only archive of DMs whose original contact record is absent on this radio.</summary>
    public IReadOnlyList<MessageRecord> GetArchivedDms(string radioId)
    {
        using var c = Open();
        return c.Query<MessageRecord>($"""
            SELECT m.Id, m.RadioId, m.ContactId, m.SortDate, m.Direction, m.Text
            {ArchivedDmFilter}
            ORDER BY m.ContactId, m.SortDate, m.Id
            """, new { radioId }).AsList();
    }
}
