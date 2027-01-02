namespace MC1.Core.Services;

public enum AlertCue { None, Mention, Direct, Restored }

public readonly record struct ChatAlert(string Title, string Body, string Key, bool AllowReply,
    MessageAlertKind Kind, string? ChannelId, AlertCue Cue, bool Silent, int Count = 1)
{
    public string DisplayTitle => Count > 1 ? L.F("{0} · {1} new", Title, Count) : Title;
}

/// <summary>Fixed burst windows per radio and destination. Never retain text or extend
/// a window forever in a busy channel. A first mention can break through once.</summary>
internal sealed class ChatBursts
{
    private readonly Dictionary<(string? Radio, string Key), Burst> _recent = new();
    private readonly record struct Burst(long Start, string? Channel, int Count, bool Mention);

    public void Read(string? radio, string key)
    {
        lock (_recent) _recent.Remove((radio, key));
    }

    public ChatAlert Next(AppSettings settings, string? radio, string key, string? channelId, string title,
        string body, bool reply, MessageAlertKind kind, bool mention, long now)
    {
        var id = (radio, key);
        Burst current;
        bool firstMention;
        lock (_recent)
        {
            if (!_recent.TryGetValue(id, out var previous) || previous.Channel != channelId || now - previous.Start >= 8000)
            {
                if (_recent.Count >= 128) _recent.Remove(_recent.MinBy(p => p.Value.Start).Key);
                previous = new(now, channelId, 0, false);
            }
            firstMention = mention && !previous.Mention;
            _recent[id] = current = previous with { Count = previous.Count + 1, Mention = previous.Mention || mention };
        }
        if (settings.HideAlertText) body = current.Mention ? L.T("You were mentioned") : L.T("New message");
        else if (current.Mention && !mention) body = L.T("You were mentioned") + " · " + body;
        if (current.Mention && settings.MarkPriorityAlerts) kind = MessageAlertKind.Mention;
        bool direct = key.StartsWith("dm:", StringComparison.Ordinal);
        var cue = firstMention ? AlertCue.Mention : direct && current.Count == 1 ? AlertCue.Direct : AlertCue.None;
        return new(title, body, key, reply, kind, channelId, cue, cue == AlertCue.None, current.Count);
    }
}
