using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Services;
using System.Text;

namespace MC1.Windows.ViewModels;

public sealed partial class ChatsViewModel
{
    [RelayCommand] private Task OpenSaved() => OpenLibrary(false);
    [RelayCommand] private Task OpenMentions() => OpenLibrary(true);

    private Task OpenLibrary(bool mentions) => Guard(async () =>
    {
        if (Core.RadioId is not { } radio || Core.Messages.ScreenLocked) return;
        var db = Core.Db;
        var messages = await Task.Run(() => db.ChatInbox(radio, mentions));
        if (Core.RadioId != radio || Core.Messages.ScreenLocked) return;
        await ShowLibrary(new ChatLibraryViewModel(radio, messages, mentions ? "Mentions" : "Saved messages", saved: !mentions));
    });

    internal async Task ShowLibrary(ChatLibraryViewModel library)
    {
        try { await AppHost.Dialogs.ShowDialog(library, library.Title, 550, 620); }
        finally { library.CancelSearch(); }
        if (library.Saved) Active?.RefreshBookmarks();
        if (library.Selection is not { } message || !library.Current) return;
        if (message.ChannelId.Length > 0 && (!int.TryParse(message.ChatKey.AsSpan(3), out var slot) ||
            Core.Db.GetChannel(library.Radio, slot)?.Id != message.ChannelId))
        {
            _main.ShowToast("Channel changed", "This message belongs to a previous channel.");
            return;
        }
        OpenSearchResult(message.ChatKey, message.Id);
    }
}

public sealed partial class ConversationViewModel
{
    private HashSet<string>? _bookmarks;
    private string BookmarkChannel => Channel?.Id ?? "";
    private HashSet<string> Bookmarks => _bookmarks ??= Core.Db.GetChatBookmarks(_radioId, Key, BookmarkChannel);

    internal bool Saved(string id) => !_retired && Bookmarks.Contains(id);

    internal void RefreshBookmarks()
    {
        if (_retired || _bookmarks == null || _radioId != Core.RadioId) return;
        var prior = _bookmarks;
        _bookmarks = null;
        prior.SymmetricExceptWith(Bookmarks);
        foreach (var row in Messages)
            if (prior.Contains(row.Id)) row.NotifySaved();
    }

    private bool CanActOn(MessageItemViewModel message) => _active && !_retired && !Core.Messages.ScreenLocked &&
        message.Conversation == this && _radioId == Core.RadioId && Messages.Contains(message);

    [RelayCommand]
    private Task ToggleSaved(MessageItemViewModel message) => Guard(() =>
    {
        if (!CanActOn(message)) return Task.CompletedTask;
        bool save = !message.IsSaved;
        if (Core.Db.SetChatBookmark(_radioId, Key, BookmarkChannel, message.Id, save))
        {
            if (save) Bookmarks.Add(message.Id);
            else Bookmarks.Remove(message.Id);
            message.NotifySaved();
        }
        else _main.ShowToast("Message unavailable", "Reopen this chat and try again.");
        return Task.CompletedTask;
    });

    [RelayCommand]
    private Task OpenThread(MessageItemViewModel message) => Guard(async () =>
    {
        if (!CanActOn(message)) return;
        var snapshot = Messages.Select(m => new ChatLibraryMessage
        {
            Id = m.Id, ChatKey = Key, ChannelId = BookmarkChannel, Sender = m.SenderDisplay, Text = m.Text,
            AtMs = m.Time.ToUnixTimeMilliseconds(), Outgoing = m.IsOutgoing, ReplyToId = m.Record?.ReplyToId,
            IsRead = true, Title = Title
        }).ToArray();
        var matches = await Task.Run(() => ChatThread.Related(snapshot, message.Id));
        if (!CanActOn(message)) return;
        await _main.Chats.ShowLibrary(new ChatLibraryViewModel(_radioId, matches, "Thread", thread: true));
    });
}

public sealed partial class MessageItemViewModel
{
    public bool IsSaved => Conversation.Saved(Id);
    public string BookmarkAction => IsSaved ? "Remove bookmark" : "Save message";
    public string BookmarkGlyph => IsSaved ? "Icon.Star" : "Icon.StarOutline";

    internal void NotifySaved()
    {
        OnPropertyChanged(nameof(IsSaved));
        OnPropertyChanged(nameof(BookmarkAction));
        OnPropertyChanged(nameof(BookmarkGlyph));
    }
}

public sealed record ChatLibraryRow(ChatLibraryMessage Source)
{
    public string Name => Source.Outgoing ? L.T("You") : string.IsNullOrWhiteSpace(Source.Sender) ? Source.Title : Source.Sender;
    public string Context => Name == Source.Title ? "" : Source.Title;
    public string When => DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(Source.AtMs, 0, 253402300799999)).LocalDateTime.ToString("g");
    public string Relation => Source.Anchor ? "Selected" : Source.Possible ? "Possible reply" : "";
    public bool Unread => !Source.Outgoing && !Source.IsRead;
    public string AccessibleName => $"{Name} {Context} {When} {Relation} {Source.Text}";
}

public sealed partial class QuickRepliesViewModel(string radio, string[] lines) : ViewModelBase
{
    public Action? Close { get; set; }
    [ObservableProperty] private string _replies = string.Join(Environment.NewLine, lines);
    [ObservableProperty] private string _error = "";

    [RelayCommand] private void Cancel() => Close?.Invoke();
    [RelayCommand] private Task Save() => Guard(() =>
    {
        var phrases = Replies.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
        if (radio != Core.RadioId || Core.Messages.ScreenLocked) Close?.Invoke();
        else if (phrases.Length > 8) Error = "Keep up to eight quick replies.";
        else if (phrases.Any(s => Encoding.UTF8.GetByteCount(s) > MessageService.MaxDirectMessageBytes))
            Error = $"Shorten each reply to {MessageService.MaxDirectMessageBytes} bytes or less.";
        else
        {
            Core.Db.SaveQuickReplies(radio, phrases);
            Close?.Invoke();
        }
        return Task.CompletedTask;
    });
}

public sealed partial class ChatLibraryViewModel : ViewModelBase
{
    private const int PageSize = AppDatabase.ChatLibraryPageSize;
    private readonly IReadOnlyList<ChatLibraryMessage>? _thread;
    private CancellationTokenSource? _pending;
    private int _offset;
    public string Radio { get; }
    public string Title { get; }
    public bool Saved { get; }
    public string Hint { get; }
    public string EmptyText => Search.Length != 0 ? "No matches" :
        Saved ? "Save a message from its menu to find it here." : "No channel mentions yet.";
    public bool Current => Radio == Core.RadioId && !Core.Messages.ScreenLocked;
    public Action? Close { get; set; }
    public ChatLibraryMessage? Selection { get; private set; }
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private IReadOnlyList<ChatLibraryRow> _rows = [];
    [ObservableProperty] private bool _searching;
    [ObservableProperty] private bool _hasNext;
    [ObservableProperty] private bool _hasPrevious;
    public bool ShowPages => HasNext || HasPrevious;
    public string Page => $"{_offset + 1}–{_offset + Rows.Count}";
    public bool Empty => Rows.Count == 0;

    public ChatLibraryViewModel(string radio, IReadOnlyList<ChatLibraryMessage> messages, string title, bool saved = false, bool thread = false)
    {
        Radio = radio;
        Saved = saved;
        Title = title;
        if (thread) _thread = messages;
        SetPage(messages, 0);
        Hint = thread ? messages.Count == 1 ? "No related replies in the loaded messages."
            : "Local thread · Possible replies are estimated from mentions and timing."
            : saved ? "Saved on this device · Deleting a message removes its bookmark."
            : "Mentions across your channels";
    }

    private void SetPage(IReadOnlyList<ChatLibraryMessage> messages, int offset)
    {
        _offset = offset;
        Rows = messages.Take(PageSize).Select(m => new ChatLibraryRow(m)).ToArray();
        HasPrevious = offset > 0;
        HasNext = messages.Count > PageSize;
        OnPropertyChanged(nameof(ShowPages));
        OnPropertyChanged(nameof(Page));
        OnPropertyChanged(nameof(Empty));
        OnPropertyChanged(nameof(EmptyText));
    }

    internal void CancelSearch() => _pending?.Cancel();
    partial void OnSearchChanged(string value) => _ = Load(0, debounce: true);
    [RelayCommand] private Task Previous() => Load(Math.Max(0, _offset - PageSize));
    [RelayCommand] private Task Next() => Load(_offset + PageSize);

    private Task Load(int offset, bool debounce = false) => Guard(async () =>
    {
        CancelSearch();
        using var pending = _pending = new CancellationTokenSource();
        var token = pending.Token;
        var q = Search.Trim();
        var db = Core.Db;
        Searching = true;
        try
        {
            if (debounce) await Task.Delay(200, token);
            if (!Current) return;
            IReadOnlyList<ChatLibraryMessage> Read() => _thread == null
                ? db.ChatInbox(Radio, !Saved, q, offset, token)
                : _thread.Where(m => q.Length == 0 || m.Sender?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
                    m.Text.Contains(q, StringComparison.OrdinalIgnoreCase) || m.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
                    .Skip(offset).Take(PageSize + 1).ToArray();
            var page = await Task.Run(Read, token);
            if (page.Count == 0 && offset > 0)
            {
                offset = Math.Max(0, offset - PageSize);
                page = await Task.Run(Read, token);
            }
            if (!token.IsCancellationRequested && Current) SetPage(page, offset);
        }
        finally
        {
            if (_pending == pending)
            {
                _pending = null;
                Searching = false;
            }
        }
    });

    [RelayCommand]
    private void GoTo(ChatLibraryRow row)
    {
        if (Searching) return;
        if (Current) Selection = row.Source;
        Close?.Invoke();
    }

    [RelayCommand] private void Dismiss() => Close?.Invoke();

    [RelayCommand]
    private Task Forget(ChatLibraryRow row) => Guard(() =>
    {
        if (!Current || !Saved || Searching) return Task.CompletedTask;
        var m = row.Source;
        Core.Db.SetChatBookmark(Radio, m.ChatKey, m.ChannelId, m.Id, false);
        return Load(_offset);
    });
}
