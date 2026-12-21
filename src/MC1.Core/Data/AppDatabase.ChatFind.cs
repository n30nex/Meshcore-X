namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    /// <summary>Local hits in the same newest-first order as message paging. Depth is
    /// one-based and includes skipped rows so the UI can load just enough history.</summary>
    public List<(string Id, int Depth)> FindInConversation(string radioId, string key, string query,
        int depth = WorkspaceHistoryDepth, CancellationToken token = default)
    {
        query = query.Trim();
        int split = key.IndexOf(':');
        if (split <= 0 || split == key.Length - 1 || query.Length == 0 || depth < 1 || radioId.Length == 0) return [];
        token.ThrowIfCancellationRequested();
        string kind = key[..split];
        string id = key[(split + 1)..];
        if (kind == "dm" && GetContact(id) is not { IsBlocked: false }) return [];
        var blocked = kind == "ch" ? GetBlockedSenders(radioId).Select(s => s.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        using var db = Open();
        using var cmd = db.CreateCommand();
        // Avoid loading thumbnail blobs, reactions and route data for every keystroke.
        cmd.CommandText = kind switch
        {
            "ch" => "SELECT Id, Text, SenderName FROM Messages WHERE RadioId=@radioId AND ChannelIndex=@id" + PageBySortDate(null),
            "dm" => "SELECT Id, Text, SenderName FROM Messages WHERE RadioId=@radioId AND ContactId=@id" + PageBySortDate(null),
            "room" => """
                SELECT Id, Text, AuthorName FROM RoomMessages WHERE SessionId=@id
                AND EXISTS (SELECT 1 FROM RemoteSessions WHERE Id=@id AND RadioId=@radioId)
                ORDER BY Timestamp DESC, CreatedAt DESC LIMIT @limit
                """,
            _ => ""
        };
        if (cmd.CommandText.Length == 0) return [];
        cmd.Parameters.AddWithValue("@radioId", radioId);
        cmd.Parameters.AddWithValue("@id", id);
        cmd.Parameters.AddWithValue("@limit", depth);
        using var reader = cmd.ExecuteReader();
        var hits = new List<(string Id, int Depth)>();
        int index = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            index++;
            string? sender = reader.IsDBNull(2) ? null : reader.GetString(2);
            if (sender is not null && blocked?.Contains(sender) == true) continue;
            if (sender?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                !reader.IsDBNull(1) && reader.GetString(1).Contains(query, StringComparison.OrdinalIgnoreCase))
                hits.Add((reader.GetString(0), index));
        }
        return hits;
    }
}
