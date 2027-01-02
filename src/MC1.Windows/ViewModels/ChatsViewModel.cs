using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Controls;
using MeshCore;

namespace MC1.Windows.ViewModels;

public enum ChatFilter { All, Unread, Direct, Channels, Rooms }

// Immutable snapshots compare by displayed state, including relative time and badge changes.
public sealed record ConversationListItem : ISummaryRow
{
    public required string Key { get; init; }
    public required string Title { get; init; }
    public string Preview { get; init; } = "";
    public bool HasDraft { get; init; }
    public string TimeText { get; init; } = "";
    public long SortKey { get; init; }
    public int Unread { get; init; }
    public int Mentions { get; init; }
    public bool IsMuted { get; init; }
    /// <summary>Pinned on this PC (listed under "Pinned"); not the radio's favourite flag.</summary>
    public bool IsPinned { get; init; }
    public bool IsRoomConnected { get; init; }
    public required string IconKey { get; init; }
    public required string AvatarText { get; init; }
    public string? Emoji { get; init; }
    public string? AvatarIcon => ShowIcon ? IconKey : null;
    public required string AvatarColor { get; init; }
    public ChatFilter Kind { get; init; }
    /// <summary>Unread messages or unseen mentions (a chat marked unread counts one).</summary>
    public bool IsUnread => Unread > 0 || Mentions > 0;
    public bool HasUnread => IsUnread;
    public bool HasUnreadMuted => Unread > 0 && IsMuted;
    public bool HasUnreadActive => IsUnread && !IsMuted;
    public bool ShowCountBadge => Unread > 0 && !IsMuted;
    public bool HasMentions => Mentions > 0;
    public bool MentionOnly => HasMentions && !ShowCountBadge;
    public string UnreadText => Unread > 99 ? "99+" : Unread.ToString();
    public bool ShowIcon => Kind != ChatFilter.Direct;
    public string AccessibleName => string.Join(", ", new[]
    {
        Title, IsMuted ? L.T("Muted") : null, HasDraft ? "Draft" : null, Preview, TimeText,
        Unread > 0 ? $"{Unread} unread" : null, Mentions > 0 ? $"@ {Mentions}" : null
    }.Where(part => !string.IsNullOrWhiteSpace(part)));
}

public sealed record ChatSectionHeader(ChatFilter Group, string Title, int Count, int Unread, bool Expanded)
{
    public bool HasUnread => Unread > 0;
    public string AccessibleName => $"{Title}, {Count} chats, {Unread} unread, {(Expanded ? "expanded" : "collapsed")}";
}

public sealed partial class ChatsViewModel : ViewModelBase
{
    // In-memory and scoped to this window. Never retain bubbles, message bodies or channel secrets.
    internal readonly record struct ReadingPosition(string? Id, double Top, int Depth, string? SelectedId,
        string? LastId = null, int Pending = 0, string? DividerId = null, MessageReceptionViewModel.PacketFocus? Focus = null);
    internal Dictionary<(string Radio, string Chat, string ChannelId), ReadingPosition> ReadingPositions { get; } = new();

    private readonly MainWindowViewModel _main;
    public CartoViewModel Carto => _main.Carto;
    private readonly Debouncer _reload;
    private bool _saveSelectionQueued;
    private int _changes, _loadedChanges;
    private List<ConversationListItem> _all = new();
    private bool _visible = true;
    [RelayCommand] private Task BrowseRegion() => BeaconViewModel.BrowseAsync();

    public ChatsViewModel(MainWindowViewModel main)
    {
        _main = main;
        _reload = new Debouncer(TimeSpan.FromMilliseconds(150), Reload);
        OnData(c =>
        {
            if (c.Kind is DataKind.Conversations or DataKind.Contacts or DataKind.Channels or DataKind.Rooms or DataKind.Sessions or DataKind.Radio)
            {
                Interlocked.Increment(ref _changes);
                _reload.Trigger();
            }
        });
    }

    /// <summary>The chats shown (after search and filter), in list order.</summary>
    public ObservableCollection<ConversationListItem> Conversations { get; } = new();
    // The All group is for pins, which appear once even in a filtered list.
    private readonly HashSet<ChatFilter> _collapsed = [];
    private readonly HashSet<ChatFilter> _collapsedResults = [];
    private HashSet<ChatFilter> Collapsed => Search.Length == 0 ? _collapsed : _collapsedResults;
    private static ChatFilter GroupOf(ConversationListItem row) => row.IsPinned ? ChatFilter.All : row.Kind;
    public ObservableCollection<object> ListRows { get; } = new();
    /// <summary>Every conversation regardless of the current search/filter.</summary>
    public IReadOnlyList<ConversationListItem> AllItems => _all;
    internal string? ItemsRadioId { get; private set; }
    internal event Action? ItemsUpdated;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private ChatFilter _filter = ChatFilter.All;
    [ObservableProperty] private ConversationListItem? _selected;
    [ObservableProperty] private ConversationViewModel? _active;
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private bool _hasArchivedDms;
    [ObservableProperty] private int _totalUnread;
    [ObservableProperty] private string _unreadSummary = "";
    [ObservableProperty] private string _emptyTitle = "";
    [ObservableProperty] private string _emptyHint = "";
    /// <summary>The empty list offers "New chat" (no chats at all) or "Clear filter" (a filter hides them all).</summary>
    [ObservableProperty] private bool _emptyOffersNewChat;
    [ObservableProperty] private bool _emptyOffersClearFilter;

    public IReadOnlyList<ChatFilter> Filters { get; } = Enum.GetValues<ChatFilter>();

    partial void OnSearchChanged(string value)
    {
        _collapsedResults.Clear();
        ApplyFilter();
    }
    partial void OnFilterChanged(ChatFilter value)
    {
        if (value != ChatFilter.All) _collapsed.Remove(value);
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleSection(ChatSectionHeader header)
    {
        if (!Collapsed.Remove(header.Group)) Collapsed.Add(header.Group);
        ApplyFilter();
    }

    private bool _rebuilding;

    partial void OnSelectedChanged(ConversationListItem? oldValue, ConversationListItem? newValue)
    {
        if (_rebuilding) return;
        if (newValue is not null && Active is not null && Active.Key == newValue.Key) return;
        SwitchChat(newValue);
    }

    private void SwitchChat(ConversationListItem? row)
    {
        Active?.Deactivate();
        Active = row is null ? null : ConversationViewModel.Create(row.Key, _main);
        ActivateSelection();
    }

    private void ActivateSelection()
    {
        var core = Core;
        var key = Active is { } chat && core.RadioId is { } radio ? radio + "|" + chat.Key : null;
        if (core.Settings.SetLastConversation(key) && !_saveSelectionQueued)
        {
            _saveSelectionQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _saveSelectionQueued = false;
                core.FlushLastConversation();
            }, DispatcherPriority.ApplicationIdle);
        }
        Active?.Activate(_visible);
    }

    // An active chat may have disappeared from Unread after opening. Back must still save
    // its draft and stop treating incoming messages as read even when Selected is null.
    internal void CloseActive()
    {
        if (Selected != null) Selected = null;
        else SwitchChat(null);
    }

    public void SetVisible(bool visible, bool forReplay = false)
    {
        _visible = visible;
        Active?.SetOpen(visible, forReplay);
    }

    // The chat list key only includes the slot number. A new radio needs a fresh conversation,
    // and a removed or repurposed slot must not inherit the previous channel's open view.
    internal void RebindChannel(ConversationViewModel previous, ChannelRecord? current)
    {
        if (Active != previous || previous.Channel is not { } channel) return;
        previous.Deactivate();
        Active = current is not null && current.Secret.AsSpan().SequenceEqual(channel.Secret)
            ? ConversationViewModel.Create(previous.Key, _main) : null;
        if (Active is null) Selected = null;
        ActivateSelection();
    }

    /// <summary>The open chat's row was clicked again: a chat marked unread while open counts as opened now.</summary>
    public void ReopenActive(string key)
    {
        if (Active is { } a && a.Key == key) a.ReleaseUnreadHold();
    }

    internal void BeginCatchUp(string radio, string? requested = null, string? exclude = null)
    {
        if (Core.RadioId != radio || Core.Messages.ScreenLocked) return;
        Reload();
        var target = HomeViewModel.UnreadQueue(_all).FirstOrDefault(c => c.Key != exclude &&
            (requested == null || c.Key == requested));
        if (target == null)
        {
            if (requested == null) _main.Navigate(Page.Home);
            return;
        }
        // A deliberate unread jump overrides an older viewport in this chat alone.
        // The usual chat picker and replay still restore saved positions unchanged.
        if (Active?.Key == target.Key) CloseActive();
        foreach (var saved in ReadingPositions.Keys.Where(k => k.Radio == radio && k.Chat == target.Key).ToArray())
            ReadingPositions.Remove(saved);
        Filter = ChatFilter.All;
        Search = "";
        if (_collapsed.Remove(GroupOf(target))) ApplyFilter();
        Selected = target;
        if (Active?.Key != target.Key) SwitchChat(target);
        Active?.RefreshCatchUp(start: true);
        _main.Navigate(Page.Chats);
    }

    public void OpenByKey(string key)
    {
        // Home already has this list. Resolve a known row directly unless the
        // radio changed or a notification arrived during/after the last query.
        if (ItemsRadioId != Core.RadioId || _loadedChanges != Volatile.Read(ref _changes) || !_all.Any(c => c.Key == key))
            Reload();
        var item = _all.FirstOrDefault(c => c.Key == key);
        if (item is null) return;
        Filter = ChatFilter.All;
        Search = "";
        if (_collapsed.Remove(GroupOf(item))) ApplyFilter();
        Selected = Conversations.FirstOrDefault(c => c.Key == key) ?? item;
        ReopenActive(key);
    }

    public void OpenSearchResult(string key, string? messageId)
    {
        OpenByKeyForce(key);
        if (Active is not { } chat || chat.Key != key) return;
        ReopenActive(key);
        if (messageId != null) chat.RevealMessage(messageId);
    }

    public void Reload()
    {
        var version = Volatile.Read(ref _changes);
        var radioId = Core.RadioId;
        if (radioId is null)
        {
            HasArchivedDms = false;
            _all = new();
            ItemsRadioId = null;
            TotalUnread = 0;
            UnreadSummary = "";
            ApplyFilter();
            ItemsUpdated?.Invoke();
            return;
        }
        var db = Core.Db;
        HasArchivedDms = db.HasArchivedDms(radioId);
        var last = db.GetChatPreviews(radioId);
        var list = new List<ConversationListItem>();
        foreach (var c in db.GetChatContacts(radioId))
        {
            if (c.IsBlocked) continue;
            var key = MessageService.DmKey(c.Id);
            last.TryGetValue(key, out var m);
            if (m is null && c.UnreadCount == 0 && c.DraftText is null) continue;
            list.Add(new ConversationListItem
            {
                Key = key,
                Title = c.DisplayName,
                HasDraft = !string.IsNullOrWhiteSpace(c.DraftText),
                Preview = m is null ? "" : m.IsOutgoing ? L.F("You: {0}", OneLine(m.Text)) : OneLine(m.Text),
                TimeText = m is null ? "" : Formatters.RelativeTime(m.Date),
                SortKey = Math.Max(c.LastMessageAt, m?.SortDate ?? 0),
                Unread = c.UnreadCount,
                Mentions = c.UnreadMentions,
                IsMuted = c.IsMuted,
                IsPinned = c.IsPinned,
                IconKey = Formatters.ContactIcon(c.ContactType),
                AvatarText = Formatters.Initials(c.DisplayName),
                Emoji = Formatters.AvatarEmoji(c.DisplayName),
                AvatarColor = Formatters.ColorFor(c.PublicKeyHex),
                Kind = ChatFilter.Direct,
            });
        }
        foreach (var ch in db.GetChannels(radioId))
        {
            var key = MessageService.ChannelKey(ch.Idx);
            last.TryGetValue(key, out var m);
            list.Add(new ConversationListItem
            {
                Key = key,
                Title = ch.DisplayName,
                HasDraft = !string.IsNullOrWhiteSpace(ch.DraftText),
                Preview = m is null ? (ch.IsPublic ? L.T("Public channel") : ch.IsHashtag ? L.T("Hashtag channel") : L.T("Private channel"))
                    : m.IsOutgoing ? L.F("You: {0}", OneLine(m.Text)) : (m.SenderName ?? "?") + ": " + OneLine(m.Text),
                TimeText = m is null ? "" : Formatters.RelativeTime(m.Date),
                SortKey = Math.Max(ch.LastMessageAt, m?.SortDate ?? 0),
                Unread = ch.UnreadCount,
                Mentions = ch.UnreadMentions,
                IsMuted = ch.IsMuted,
                IsPinned = ch.IsPinned,
                IconKey = ch.IsPublic ? "Icon.Earth" : ch.IsHashtag ? "Icon.Pound" : "Icon.Lock",
                AvatarText = ch.IsHashtag ? "#" : Formatters.Initials(ch.DisplayName),
                AvatarColor = ch.IsPublic ? "#22A559" : Formatters.ColorFor(ch.Secret.ToHex()),
                Kind = ChatFilter.Channels,
            });
        }
        foreach (var r in db.GetRemoteSessions(radioId).Where(s => s.IsRoom))
        {
            var key = MessageService.RoomKey(r.Id);
            last.TryGetValue(key, out var m);
            list.Add(new ConversationListItem
            {
                Key = key,
                Title = r.Name,
                HasDraft = !string.IsNullOrWhiteSpace(r.DraftText),
                Preview = m is null ? (r.IsConnected ? L.T("Room · signed in") : L.T("Room · not signed in"))
                    : m.IsOutgoing ? L.F("You: {0}", OneLine(m.Text)) : $"{m.SenderName}: {OneLine(m.Text)}",
                TimeText = m is null ? "" : Formatters.RelativeTime(m.Date),
                SortKey = Math.Max(r.LastActivity, m?.SortDate ?? 0),
                Unread = r.UnreadCount,
                IsMuted = r.NotificationLevel == (int)NotificationLevel.Muted,
                IsPinned = r.IsPinned,
                IsRoomConnected = r.IsConnected,
                IconKey = "Icon.ForumOutline",
                AvatarText = Formatters.Initials(r.Name),
                Emoji = Formatters.AvatarEmoji(r.Name),
                AvatarColor = "#F59E0B",
                Kind = ChatFilter.Rooms,
            });
        }
        // Pinned chats first (newest first among them), then the rest.
        var previous = _all.ToDictionary(row => row.Key);
        _all = list.OrderByDescending(x => x.IsPinned).ThenByDescending(x => x.SortKey)
            .Select(row => previous.TryGetValue(row.Key, out var old) && old == row ? old : row).ToList();
        TotalUnread = _all.Where(x => !x.IsMuted).Sum(x => x.Unread);
        var chats = _all.Count(x => x.HasUnreadActive);
        UnreadSummary = TotalUnread == 0 ? "" : L.Plural(chats, "{1} unread in {0} chat", "{1} unread in {0} chats", TotalUnread);
        ApplyFilter();
        ItemsRadioId = radioId;
        _loadedChanges = version;
        Active?.RefreshCatchUp();
        ItemsUpdated?.Invoke();
    }

    private static string OneLine(string s)
    {
        s = MC1.Core.Mecp.MecpCatalog.DisplayText(s);
        // Shared contacts show as "Contact: name" rather than their long key.
        if (s.Contains('<')) s = string.Concat(LinkDetector.Tokenize(s).Select(t => t.Text));
        var t = s.Replace('\n', ' ').Replace('\r', ' ');
        return t.Length > 90 ? t[..90] + "…" : t;
    }

    /// <summary>
    /// The chats to list for a search and filter, like the iPhone app: a search looks through every chat whatever the
    /// filter (which stays selected), and a search of only spaces finds nothing rather than showing the filter.
    /// </summary>
    public static IReadOnlyList<ConversationListItem> FilterItems(IEnumerable<ConversationListItem> all, ChatFilter filter, string search)
    {
        if (search.Length > 0)
        {
            var q = search.Trim();
            if (q.Length == 0) return [];
            return all.Where(c => c.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) || c.Preview.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        }
        return all.Where(c => filter switch
        {
            ChatFilter.Unread => c.IsUnread && !c.IsMuted,
            ChatFilter.Direct => c.Kind == ChatFilter.Direct,
            ChatFilter.Channels => c.Kind == ChatFilter.Channels,
            ChatFilter.Rooms => c.Kind == ChatFilter.Rooms,
            _ => true,
        }).ToList();
    }

    private void ApplyFilter()
    {
        var items = FilterItems(_all, Filter, Search);
        var selectedKey = Active?.Key ?? Selected?.Key;
        _rebuilding = true;
        try
        {
            var visible = new List<ConversationListItem>(items.Count);
            var rows = new List<object>(items.Count + 4);
            var groups = items.ToLookup(GroupOf);
            foreach (var kind in new[] { ChatFilter.All, ChatFilter.Channels, ChatFilter.Direct, ChatFilter.Rooms })
            {
                if (!groups.Contains(kind)) continue;
                var group = groups[kind];
                var title = kind switch
                {
                    ChatFilter.All => L.T("Pinned"),
                    ChatFilter.Channels => L.T("Channels"),
                    ChatFilter.Direct => L.T("Direct"),
                    _ => L.T("Rooms"),
                };
                var expanded = !Collapsed.Contains(kind);
                rows.Add(new ChatSectionHeader(kind, title, group.Count(), group.Where(c => !c.IsMuted).Sum(c => c.Unread), expanded));
                if (!expanded) continue;
                foreach (var row in group) { visible.Add(row); rows.Add(row); }
            }
            UpdateRows(Conversations, visible);
            UpdateRows(ListRows, rows);
            // Keep the active conversation without recreating it.
            Selected = selectedKey is null ? null : Conversations.FirstOrDefault(c => c.Key == selectedKey);
        }
        finally { _rebuilding = false; }
        IsEmpty = items.Count == 0;
        UpdateEmptyState();
    }

    // Each chat and group occurs once. Remove obsolete snapshots first so that a new
    // message moving one chat to the top doesn't rebind all the intervening controls.
    private static void UpdateRows<T>(ObservableCollection<T> current, List<T> next)
    {
        if (current.SequenceEqual(next)) return;
        var remaining = next.ToHashSet();
        for (int i = current.Count - 1; i >= 0; --i)
            if (!remaining.Contains(current[i])) current.RemoveAt(i);
        remaining.IntersectWith(current);
        for (int i = 0; i < next.Count; i++)
        {
            var row = next[i];
            if (!remaining.Contains(row)) current.Insert(i, row);
            else if (!Equals(current[i], row)) current.Move(current.IndexOf(row), i);
        }
    }

    private void UpdateEmptyState()
    {
        EmptyOffersNewChat = false;
        EmptyOffersClearFilter = false;
        if (Search.Length > 0)
        {
            EmptyTitle = Search.Trim() is { Length: > 0 } q ? L.F("No results for “{0}”", q) : L.T("No results");
            EmptyHint = L.T("Check the spelling or try a new search.");
            return;
        }
        if (Filter != ChatFilter.All && _all.Count > 0)
        {
            (EmptyTitle, EmptyHint) = Filter switch
            {
                ChatFilter.Unread => (L.T("No unread messages"), L.T("You're all caught up.")),
                ChatFilter.Direct => (L.T("No direct messages"), L.T("Start a chat from Contacts.")),
                ChatFilter.Channels => (L.T("No channels"), L.T("Join or create a channel.")),
                _ => (L.T("No rooms"), L.T("Join a room from Contacts.")),
            };
            EmptyOffersClearFilter = true;
            return;
        }
        EmptyTitle = L.T("No conversations yet");
        EmptyHint = L.T("Connect your radio, then start a chat with a contact or join a channel.");
        EmptyOffersNewChat = true;
    }

    [RelayCommand]
    private void ClearFilter() => Filter = ChatFilter.All;

    [RelayCommand]
    private async Task NewChat()
    {
        var vm = new NewChatViewModel(this);
        await AppHost.Dialogs.ShowDialog(vm, L.T("New conversation"), 460, 560);
    }

    [RelayCommand]
    private void MarkRead(ConversationListItem item)
    {
        Core.Messages.MarkRead(item.Key);
        ReopenActive(item.Key);
    }

    /// <summary>"Mark as read" / "Mark as unread": an unread chat stays unread until it is opened.</summary>
    [RelayCommand]
    private async Task ToggleReadState(ConversationListItem item)
    {
        var markRead = Core.Messages.IsUnread(item.Key);
        await Guard(() =>
        {
            Core.Messages.SetReadState(item.Key, markRead);
            // The chat on screen stays unread until it is opened again (its row clicked, or a message sent).
            if (Active is { } a && a.Key == item.Key)
            {
                if (markRead) a.ReleaseUnreadHold();
                else a.HoldUnread();
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>Pins the chat to the top of the list, or unpins it (on this PC; the radio's favourite flag is separate).</summary>
    [RelayCommand]
    private async Task TogglePin(ConversationListItem item)
    {
        // The row may be older than the saved pin (changed in the chat's details meanwhile): flip what is saved.
        var pinned = Core.Messages.IsPinned(item.Key);
        await Guard(() => { Core.Messages.SetPinned(item.Key, !pinned); return Task.CompletedTask; });
        Reload();
    }

    [RelayCommand]
    private void ToggleMute(ConversationListItem item)
    {
        var level = item.IsMuted ? NotificationLevel.All : NotificationLevel.Muted;
        if (item.Key.StartsWith("dm:") && Core.Contacts.Get(item.Key[3..]) is { } c) Core.Contacts.SetNotificationLevel(c, level);
        else if (item.Key.StartsWith("ch:") && Core.RadioId is { } rid && Core.Db.GetChannel(rid, int.Parse(item.Key[3..])) is { } ch) Core.Channels.SetNotificationLevel(ch, level);
        else if (item.Key.StartsWith("room:") && Core.Db.GetRemoteSession(item.Key[5..]) is { } room) Core.Rooms.SetNotificationLevel(room, level);
        Core.Notify(DataKind.Conversations);
        // Muted chats don't count towards the unread totals (taskbar, tray, lock screen).
        Core.Messages.UpdateBadge();
    }

    [RelayCommand]
    private async Task ClearConversation(ConversationListItem item)
    {
        if (!await AppHost.Dialogs.Confirm(L.F("Clear {0}?", item.Title), L.T("Deletes this conversation's messages from this PC. Your radio and contacts aren't changed."), L.T("Clear"), true)) return;
        if (item.Key.StartsWith("dm:")) Core.Db.ClearDirectMessages(item.Key[3..]);
        else if (item.Key.StartsWith("ch:") && Core.RadioId is { } rid && Core.Db.GetChannel(rid, int.Parse(item.Key[3..])) is { } ch) Core.Channels.ClearMessages(ch);
        else if (item.Key.StartsWith("room:")) Core.Db.ClearRoomMessages(item.Key[5..]);
        Core.Messages.MarkRead(item.Key);
        Core.Notify(DataKind.Messages, item.Key);
        Core.Notify(DataKind.Conversations);
    }

    [RelayCommand]
    private async Task CustomizeAppearance(ConversationListItem item) =>
        await AppHost.Dialogs.ShowDialog(new ChatAppearanceViewModel(item.Key, L.F("Appearance · {0}", item.Title)), L.T("Chat appearance"), 860, 700);

    [RelayCommand]
    private Task OpenArchivedDms() => Guard(async () =>
    {
        if (Core.RadioId is not { } radioId) return;
        var rows = await Task.Run(() => Core.Db.GetArchivedDms(radioId));
        if (Core.RadioId != radioId) return;
        if (rows.Count == 0) { HasArchivedDms = false; return; }
        await AppHost.Dialogs.ShowDialog(new ArchivedDmsViewModel(rows), L.T("Archived DMs"), 640, 600);
    });

    [RelayCommand]
    private void MarkAllRead()
    {
        if (ItemsRadioId is not { } radio || Core.RadioId != radio) return;
        Core.Messages.MarkAllRead(radio);
        Active?.ReleaseUnreadHold();
        Reload();
    }
}

/// <summary>Picker for starting a DM, joining a channel or opening a room.</summary>
public sealed partial class NewChatViewModel : ViewModelBase
{
    private readonly ChatsViewModel _chats;

    public NewChatViewModel(ChatsViewModel chats)
    {
        _chats = chats;
        _all = Core.Contacts.GetAll().Where(c => c.ContactType != ContactType.Repeater && !c.IsBlocked).OrderBy(c => c.DisplayName).ToList();
        ApplyFilter();
    }

    private readonly List<ContactRecord> _all;
    public ObservableCollection<ContactRecord> Contacts { get; } = new();
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _hashtag = "";
    [ObservableProperty] private string _privateName = "";
    [ObservableProperty] private string _channelLink = "";
    [ObservableProperty] private string? _error;
    public Action? Close { get; set; }

    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        Contacts.Clear();
        foreach (var c in _all.Where(c => Search.Length == 0 || c.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase))) Contacts.Add(c);
    }

    [RelayCommand]
    private async Task OpenContact(ContactRecord c)
    {
        if (c.ContactType == ContactType.Room)
        {
            Close?.Invoke();
            await RoomLoginFlow.JoinAsync(c);
            return;
        }
        Close?.Invoke();
        _chats.OpenByKeyForce(MessageService.DmKey(c.Id));
    }

    [RelayCommand]
    private async Task JoinHashtag()
    {
        Error = null;
        try
        {
            var ch = await Core.Channels.JoinHashtagAsync(Hashtag);
            Close?.Invoke();
            _chats.OpenByKeyForce(MessageService.ChannelKey(ch.Idx));
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private async Task CreatePrivate()
    {
        Error = null;
        if (string.IsNullOrWhiteSpace(PrivateName)) { Error = L.T("Enter a channel name."); return; }
        try
        {
            var ch = await Core.Channels.CreatePrivateAsync(PrivateName.Trim());
            Close?.Invoke();
            _chats.OpenByKeyForce(MessageService.ChannelKey(ch.Idx));
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private async Task JoinPublic()
    {
        Error = null;
        try
        {
            var ch = await Core.Channels.AddPublicAsync();
            Close?.Invoke();
            _chats.OpenByKeyForce(MessageService.ChannelKey(ch.Idx));
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private async Task JoinFromLink()
    {
        Error = null;
        try
        {
            var ch = await Core.Channels.JoinFromUriAsync(ChannelLink);
            Close?.Invoke();
            _chats.OpenByKeyForce(MessageService.ChannelKey(ch.Idx));
        }
        catch (Exception ex) { Error = ex.Message; }
    }
}

public sealed partial class ChatsViewModel
{
    /// <summary>Opens a conversation even if it has no messages yet.</summary>
    public void OpenByKeyForce(string key)
    {
        Reload();
        var item = _all.FirstOrDefault(c => c.Key == key);
        if (item is null && key.StartsWith("dm:") && Core.Db.GetContact(key[3..]) is { IsBlocked: false } c &&
            c.RadioId == Core.RadioId)
        {
            item = new ConversationListItem
            {
                Key = key, Title = c.DisplayName, IconKey = Formatters.ContactIcon(c.ContactType),
                AvatarText = Formatters.Initials(c.DisplayName), Emoji = Formatters.AvatarEmoji(c.DisplayName), AvatarColor = Formatters.ColorFor(c.PublicKeyHex), Kind = ChatFilter.Direct,
                SortKey = long.MaxValue,
            };
            _all.Insert(0, item);
        }
        if (item is null) return;
        Filter = ChatFilter.All;
        Search = "";
        _collapsed.Remove(GroupOf(item));
        ApplyFilter();
        Selected = Conversations.FirstOrDefault(x => x.Key == key);
        _main.Navigate(Page.Chats);
    }
}
