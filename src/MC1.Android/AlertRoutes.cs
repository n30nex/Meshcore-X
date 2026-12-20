using System.Text.Json;

namespace Xcan.Mobile;

/// <summary>Bounded, app-private notification destinations. Never store the message, sender or channel secret.</summary>
internal sealed class AlertRoutes
{
    // Keep a small history even if a card is swiped away without opening its chat.
    private const int Capacity = 64;
    private readonly List<Route> _items;
    private readonly Action<string> _save;
    private sealed record Route(string Radio, string Chat, string Token);

    internal AlertRoutes(string? saved, Action<string> save)
    {
        _save = save;
        try
        {
            _items = saved == null ? [] : (JsonSerializer.Deserialize<List<Route>>(saved) ?? [])
                .Where(x => x is { Radio.Length: > 0, Chat.Length: > 0 } && Guid.TryParseExact(x.Token, "N", out _))
                .TakeLast(Capacity).ToList();
        }
        catch (JsonException) { _items = []; }
    }

    internal string For(string radio, string chat)
    {
        lock (_items)
        {
            var current = _items.Find(x => x.Radio == radio && x.Chat == chat);
            if (current != null)
            {
                if (_items[^1] == current) return current.Token;
                _items.Remove(current);
            }
            if (_items.Count == Capacity) _items.RemoveAt(0);
            current ??= new Route(radio, chat, Guid.NewGuid().ToString("N"));
            _items.Add(current);
            _save(JsonSerializer.Serialize(_items));
            return current.Token;
        }
    }

    internal string? Resolve(string? radio, string? token)
    {
        if (radio == null || token is not { Length: 32 }) return null;
        lock (_items) return _items.Find(x => x.Radio == radio && x.Token == token)?.Chat;
    }

    internal string? Remove(string radio, string chat)
    {
        lock (_items)
        {
            var item = _items.Find(x => x.Radio == radio && x.Chat == chat);
            if (item == null) return null;
            _items.Remove(item);
            _save(JsonSerializer.Serialize(_items));
            return item.Token;
        }
    }
}
