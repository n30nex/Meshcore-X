using MC1.Core.Data;
using MC1.Core.Utilities;

namespace MC1.Core.Services;

/// <summary>Build one local conversation from the loaded window. Never emit a thread identifier over the radio.</summary>
public static class ChatThread
{
    public static IReadOnlyList<ChatLibraryMessage> Related(IReadOnlyList<ChatLibraryMessage> rows, string selectedId)
    {
        var selected = rows.FirstOrDefault(m => m.Id == selectedId);
        if (selected == null) return [];
        var sameChat = rows.Where(m => m.ChatKey == selected.ChatKey && m.ChannelId == selected.ChannelId).ToArray();
        var ids = sameChat.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var edges = new Dictionary<string, List<(string Id, bool Possible)>>();
        var bySender = new Dictionary<string, ChatLibraryMessage>(StringComparer.OrdinalIgnoreCase);
        void Connect(string a, string b, bool possible)
        {
            if (!edges.TryGetValue(a, out var list)) edges[a] = list = [];
            list.Add((b, possible));
        }

        foreach (var row in sameChat)
        {
            var parent = row.ReplyToId;
            var inferred = parent == null;
            if (inferred && row.Text.Contains("@[", StringComparison.Ordinal))
            {
                var names = MentionUtilities.ExtractMentions(row.Text);
                // A group mention is not a reliable indication of a single intended recipient.
                if (names.Count == 1 && bySender.TryGetValue(names[0], out var prior) &&
                    row.AtMs - prior.AtMs is >= 0 and <= 30 * 60_000)
                    parent = prior.Id;
            }
            if (parent != null && parent != row.Id && ids.Contains(parent))
            {
                Connect(parent, row.Id, inferred);
                Connect(row.Id, parent, inferred);
            }
            if (!string.IsNullOrWhiteSpace(row.Sender)) bySender[row.Sender] = row;
        }

        var pending = new Queue<string>();
        var matches = new Dictionary<string, bool> { [selectedId] = false };
        pending.Enqueue(selectedId);
        while (pending.TryDequeue(out var id))
        {
            if (!edges.TryGetValue(id, out var links)) continue;
            foreach (var link in links)
                if (matches.TryAdd(link.Id, matches[id] || link.Possible)) pending.Enqueue(link.Id);
        }
        return sameChat.Where(m => matches.ContainsKey(m.Id))
            .Select(m => m with { Anchor = m.Id == selectedId, Possible = matches[m.Id] }).ToArray();
    }
}
