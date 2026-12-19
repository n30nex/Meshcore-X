using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public enum WorkspaceKind { Contact, Repeater, Channel, Room, Message }
public sealed record WorkspaceHit(WorkspaceKind Kind, string Key, string Title,
    string? MessageId = null, string? Preview = null, long SortDate = 0);

public sealed partial class AppDatabase
{
    public const int WorkspaceHistoryDepth = 5000;

    /// <summary>Search only currently addressable conversations, using the same paging order as Chats.
    /// No wildcard syntax, key material, archived DMs, blocked senders or image blobs in the results.</summary>
    public IReadOnlyList<WorkspaceHit> SearchWorkspace(string radioId, string query, CancellationToken ct = default)
    {
        var q = query.Trim();
        if (q.Length == 0 || string.IsNullOrWhiteSpace(radioId)) return [];
        ct.ThrowIfCancellationRequested();
        bool Matches(string? value) => value?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
        var nodes = new List<WorkspaceHit>();
        const int resultLimit = 12;
        var messages = new List<WorkspaceHit>(resultLimit);
        var threads = new Dictionary<string, string>();
        foreach (var ch in GetChannels(radioId))
        {
            string key = MessageService.ChannelKey(ch.Idx);
            threads[key] = ch.DisplayName;
            if (Matches(ch.DisplayName)) nodes.Add(new(WorkspaceKind.Channel, key, ch.DisplayName));
        }
        foreach (var room in GetRemoteSessions(radioId).Where(s => s.IsRoom))
        {
            string key = MessageService.RoomKey(room.Id);
            threads[key] = room.Name;
            if (Matches(room.Name)) nodes.Add(new(WorkspaceKind.Room, key, room.Name));
        }
        // Avoid loading routes, drafts and other fields or formatting hundreds of
        // public keys on each keystroke when the text cannot be a hex prefix.
        using var db = Open();
        bool keyPrefix = q.All(char.IsAsciiHexDigit);
        foreach (var contact in db.Query<ContactRecord>("""
            SELECT Id, Name, Nickname, Type, PublicKey FROM Contacts
            WHERE RadioId=@radioId AND IsBlocked=0 ORDER BY Name COLLATE NOCASE
            """, new { radioId }, buffered: false))
        {
            ct.ThrowIfCancellationRequested();
            var title = contact.DisplayName;
            threads[MessageService.DmKey(contact.Id)] = title;
            if (!Matches(title) && !Matches(contact.Name) &&
                !(keyPrefix && contact.PublicKeyHex.StartsWith(q, StringComparison.OrdinalIgnoreCase))) continue;
            var kind = contact.ContactType == ContactType.Repeater ? WorkspaceKind.Repeater : WorkspaceKind.Contact;
            nodes.Add(new(kind, contact.Id, title));
        }
        var blocked = GetBlockedSenders(radioId).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in GetChatPreviews(radioId).Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (!threads.TryGetValue(key, out var title)) continue;
            var split = key.IndexOf(':');
            using var cmd = db.CreateCommand();
            cmd.CommandText = key[..split] switch
            {
                "dm" => """
                    SELECT Id, Text, SenderName, SortDate FROM Messages WHERE RadioId=@radioId AND ContactId=@id
                    ORDER BY SortDate DESC, rowid DESC LIMIT @depth
                    """,
                "ch" => """
                    SELECT Id, Text, SenderName, SortDate FROM Messages
                    WHERE RadioId=@radioId AND ChannelIndex=@id AND ContactId IS NULL
                    ORDER BY SortDate DESC, rowid DESC LIMIT @depth
                    """,
                _ => """
                    SELECT Id, Text, AuthorName AS SenderName, Timestamp * 1000 AS SortDate FROM RoomMessages
                    WHERE SessionId=@id ORDER BY Timestamp DESC, CreatedAt DESC LIMIT @depth
                    """
            };
            cmd.Parameters.AddWithValue("@radioId", radioId);
            cmd.Parameters.AddWithValue("@id", key[(split + 1)..]);
            cmd.Parameters.AddWithValue("@depth", WorkspaceHistoryDepth);
            using var reader = cmd.ExecuteReader();
            // Read only search fields for misses. Keep .NET's ordinal Unicode matching and
            // cancellation per row, without allocating models or message IDs for the entire history.
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                // Chats are newest first. Equal dates keep the original conversation/row order.
                long Date() => reader.IsDBNull(3) ? 0 : reader.GetInt64(3);
                if (messages.Count == resultLimit && Date() <= messages[^1].SortDate) break;
                var sender = reader.IsDBNull(2) ? null : reader.GetString(2);
                if (sender is not null && blocked.Count != 0 && blocked.Contains(sender)) continue;
                var text = reader.IsDBNull(1) ? "" : reader.GetString(1);
                if (!Matches(text) && !Matches(sender)) continue;
                long date = Date();
                int pos = messages.Count;
                while (pos > 0 && messages[pos - 1].SortDate < date) pos--;
                if (messages.Count == resultLimit) messages.RemoveAt(resultLimit - 1);
                string preview = string.IsNullOrEmpty(sender) ? text : $"{sender} · {text}";
                messages.Insert(pos, new(WorkspaceKind.Message, key, title, reader.GetString(0),
                    preview.ReplaceLineEndings(" "), date));
            }
        }
        return nodes.OrderByDescending(n => n.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .Take(resultLimit).Concat(messages).ToList();
    }
}
