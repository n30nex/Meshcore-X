namespace MC1.Windows.ViewModels;

internal readonly record struct InputEntry(string Text, int Caret);

/// <summary>One editor's temporary navigation state. The original draft survives a trip through history.</summary>
internal sealed class InputHistory
{
    internal const int Limit = 50;
    private readonly List<string> _lines = [];
    private int _index = -1;
    private InputEntry _draft;
    internal bool Browsing => _index >= 0;

    public void Reset()
    {
        _index = -1;
        _lines.Clear();
        _draft = default;
    }

    public void Edited(string text)
    {
        if (_index >= 0 && _lines[_index] != text) Reset();
    }

    // Browsing alone must never overwrite an autosaved draft.
    public string DraftForSave(string current) => _index >= 0 && _lines[_index] == current ? _draft.Text : current;

    public InputEntry? Move(bool older, string current, int caret, IEnumerable<string> newestFirst)
    {
        Edited(current);
        if (_index < 0)
        {
            if (!older) return null;
            foreach (var line in newestFirst)
            {
                if (string.IsNullOrWhiteSpace(line) || (_lines.Count > 0 && _lines[^1] == line)) continue;
                _lines.Add(line);
                if (_lines.Count == Limit) break;
            }
            if (_lines.Count == 0) return null;
            _draft = new(current, Math.Clamp(caret, 0, current.Length));
        }
        if (!older && _index == 0)
        {
            var draft = _draft;
            Reset();
            return draft;
        }
        _index = Math.Min(_lines.Count - 1, _index + (older ? 1 : -1));
        var text = _lines[_index];
        return new(text, text.Length);
    }
}

/// <summary>In-memory commands for a single console, partitioned by local radio and remote public key.</summary>
internal sealed class CommandHistory
{
    private readonly Dictionary<(string?, string?), List<string>> _targets = new();
    private (string?, string?) _target;
    private readonly InputHistory _cursor = new();

    public bool Select(string? radio, byte[]? remote)
    {
        var key = (radio, remote is null ? null : Convert.ToHexString(remote));
        if (_target == key) return false;
        _cursor.Reset();
        _target = key;
        return true;
    }

    public void Edited(string text) => _cursor.Edited(text);

    public IReadOnlyList<string> Recent => _targets.GetValueOrDefault(_target) ?? [];

    public InputEntry? Move(bool older, string current, int caret) =>
        Sensitive(current) ? null : _cursor.Move(older, current, caret, _targets.GetValueOrDefault(_target) ?? []);

    // Return the safe transcript line. The original command still goes to the intended radio.
    public string Record(string command)
    {
        _cursor.Reset();
        if (Sensitive(command)) return "••••";
        if (!_targets.TryGetValue(_target, out var lines))
        {
            if (_targets.Count >= 32) _targets.Remove(_targets.Keys.First());
            _targets[_target] = lines = [];
        }
        if (lines.Count == 0 || lines[0] != command)
        {
            lines.Insert(0, command);
            if (lines.Count > InputHistory.Limit) lines.RemoveAt(lines.Count - 1);
        }
        return command;
    }

    public static string Transcript(string command, string text) =>
        Sensitive(command) && !text.Equals("OK", StringComparison.OrdinalIgnoreCase) ? "••••" : text;

    // In ordinary conversation, words like "pass" or "key" are not commands.
    public static bool SensitiveChat(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (!trimmed.IsEmpty && trimmed[0] == '/') trimmed = trimmed[1..];
        var end = trimmed.IndexOfAny(' ', '\t', '=');
        if (end < 0) return false;
        var verb = trimmed[..end].ToString().ToLowerInvariant();
        return verb is "password" or "passwd" or "pwd" or "pin" or "login" or "auth" or "secret" or "token"
            or "privkey" or "apikey" or "passphrase" || (verb is "get" or "set" or "wifi" && Sensitive(text));
    }

    internal static bool Sensitive(string command)
    {
        // Include firmware names such as wifi.pwd and guest.password as well as direct login commands.
        var tokens = command.Split([' ', '\t', '\r', '\n', '.', '=', ':', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var word = tokens[i].ToLowerInvariant();
            if (word is "password" or "passwd" or "pass" or "pwd" or "pin" or "psk" or "login" or "auth"
                or "secret" or "token" or "private" or "privkey" or "apikey" or "passphrase" ||
                word == "key" && (i == 0 || !tokens[i - 1].Equals("public", StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }
}
