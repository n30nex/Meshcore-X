using Dapper;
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
        var messages = new List<WorkspaceHit>();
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
        foreach (var contact in GetContacts(radioId).Where(c => !c.IsBlocked))
        {
            threads[MessageService.DmKey(contact.Id)] = contact.DisplayName;
            var kind = contact.ContactType == ContactType.Repeater ? WorkspaceKind.Repeater : WorkspaceKind.Contact;
            if (Matches(contact.DisplayName) || Matches(contact.Name) || contact.PublicKeyHex.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                nodes.Add(new(kind, contact.Id, contact.DisplayName));
        }
        var blocked = GetBlockedSenders(radioId).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var db = Open();
        foreach (var key in GetChatPreviews(radioId).Keys)
        {
            ct.ThrowIfCancellationRequested();
            if (!threads.TryGetValue(key, out var title)) continue;
            var (kind, id) = (key[..key.IndexOf(':')], key[(key.IndexOf(':') + 1)..]);
            var sql = kind switch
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
            int count = 0;
            foreach (var row in db.Query<WorkspaceLine>(sql, new { radioId, id, depth = WorkspaceHistoryDepth }, buffered: false))
            {
                ct.ThrowIfCancellationRequested();
                if (row.SenderName is { } name && blocked.Contains(name)) continue;
                if (!Matches(row.Text) && !Matches(row.SenderName)) continue;
                string preview = string.IsNullOrEmpty(row.SenderName) ? row.Text : $"{row.SenderName} · {row.Text}";
                messages.Add(new(WorkspaceKind.Message, key, title, row.Id, preview.ReplaceLineEndings(" "), row.SortDate));
                if (++count == 12) break;
            }
        }
        return nodes.OrderByDescending(n => n.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Title.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .Take(12).Concat(messages.OrderByDescending(m => m.SortDate).Take(12)).ToList();
    }

    private sealed class WorkspaceLine
    {
        public string Id { get; init; } = "";
        public string Text { get; init; } = "";
        public string? SenderName { get; init; }
        public long SortDate { get; init; }
    }
}
