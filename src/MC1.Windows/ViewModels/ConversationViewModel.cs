using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MeshCore;

using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public enum ConversationKind { Direct, Channel, Room }

public sealed partial class ConversationViewModel : ViewModelBase
{
    private const int PageSize = 200;
    private readonly MainWindowViewModel _main;
    private readonly string _radioId;
    private (string, string, string) ReadingKey => (_radioId, Key, Channel?.Id ?? "");
    internal event Action? LeavingChat;
    internal event Action? ReadingRestored;
    internal ChatsViewModel.ReadingPosition? ReadingPosition =>
        _main?.Chats?.ReadingPositions.TryGetValue(ReadingKey, out var position) == true ? position : null;

    internal void RememberPosition(ChatsViewModel.ReadingPosition? position)
    {
        if (_retired || !_open || _main?.Chats?.ReadingPositions is not { } positions) return;
        positions.Remove(ReadingKey, out var previous);
        if (position is null) return;
        if (positions.Count >= 64) positions.Remove(positions.Keys.First());
        // The marker is part of a bubble's height. Restoring just the row
        // would move the text by one full divider on a quick channel switch.
        positions[ReadingKey] = position.Value with
        {
            DividerId = position.Value.Id != null && _keepDivider ? _dividerId : null,
            Focus = position.Value.SelectedId == null ? null : Reception != null ? Reception.CaptureFocus() :
                (_inspectionPending != null && previous.SelectedId == position.Value.SelectedId ? previous.Focus : null)
        };
    }
    private readonly Debouncer _reload;
    private int _limit = PageSize;
    private bool _active;
    private Action<DataChange>? _handler;

    private ConversationViewModel(string key, ConversationKind kind, MainWindowViewModel main)
    {
        Key = key;
        _radioId = Core.RadioId ?? "";
        Kind = kind;
        _main = main;
        _reload = new Debouncer(TimeSpan.FromMilliseconds(60), LoadMessages);
        _draftSave = new Debouncer(TimeSpan.FromMilliseconds(500), SaveDraft);
        ReadDisplaySettings();
    }

    // Measure one anonymous bubble during idle layout. No channel, message
    // record, history query, subscription or open/read state is involved.
    internal static MessageItemViewModel LayoutRow(MainWindowViewModel main) => new()
    {
        Id = string.Empty,
        Conversation = new ConversationViewModel(string.Empty, ConversationKind.Channel, main)
    };

    public static ConversationViewModel? Create(string key, MainWindowViewModel main)
    {
        ConversationViewModel? vm = null;
        if (key.StartsWith("dm:") && Core.Db.GetContact(key[3..]) is { } c)
            vm = new ConversationViewModel(key, ConversationKind.Direct, main) { Contact = c };
        else if (key.StartsWith("ch:") && Core.RadioId is { } rid && Core.Db.GetChannel(rid, int.Parse(key[3..])) is { } ch)
            vm = new ConversationViewModel(key, ConversationKind.Channel, main) { Channel = ch };
        else if (key.StartsWith("room:") && Core.Db.GetRemoteSession(key[5..]) is { } r)
            vm = new ConversationViewModel(key, ConversationKind.Room, main) { Room = r };
        vm?.RefreshHeader();
        vm?.RefreshAppearance();
        if (vm is null) return null;
        var unread = vm.Channel?.UnreadCount ?? vm.Contact?.UnreadCount ?? vm.Room!.UnreadCount;
        if (vm.ReadingPosition is { } saved)
        {
            // Activation can run before the restored viewport has been laid out.
            vm._followingLatest = saved.Id is null;
            vm._dividerId = saved.DividerId;
            vm._keepDivider = saved.DividerId != null;
            vm._limit = Math.Clamp(saved.Depth + unread + 10, PageSize, MC1.Core.Data.AppDatabase.WorkspaceHistoryDepth);
        }
        vm.LoadMessages(unread, initial: true);
        vm.LoadDraft();
        return vm;
    }

    public string Key { get; }
    public ConversationKind Kind { get; }
    public ContactRecord? Contact { get; private set; }
    public ChannelRecord? Channel { get; private set; }
    public RemoteSessionRecord? Room { get; private set; }

    private readonly MessageWindow _window = new();
    public ObservableCollection<MessageItemViewModel> Messages => _window;

    // A history jump may reveal thousands of rows. Present one complete window
    // to the virtualizer while retaining the existing row models and bindings.
    private sealed class MessageWindow : ObservableCollection<MessageItemViewModel>
    {
        public void ResetTo(List<MessageItemViewModel> rows)
        {
            CheckReentrancy();
            Items.Clear();
            if (Items is List<MessageItemViewModel> list) list.AddRange(rows);
            else foreach (var item in rows) Items.Add(item);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
        }
    }
    [ObservableProperty] private IReadOnlyList<string> _mentionSuggestions = [];
    [ObservableProperty] private int _mentionIndex;
    private string[]? _mentionNames;
    public ObservableCollection<string> QuickEmoji { get; } = new();

    [ObservableProperty] private string _title = "";
    public string ConversationDetails => IsBeaconChannel ? Subtitle : $"{Subtitle} · Beacon unavailable for private chats";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HeaderSubtitle), nameof(ConversationDetails))] private string _subtitle = "";
    public string HeaderSubtitle => AdvancedMode || IsRoom ? Subtitle : Subtitle.Split(" · ", 2)[0];
    [ObservableProperty] private string _avatarText = "";
    [ObservableProperty] private string _avatarColor = "#2463EB";
    [ObservableProperty] private string _iconKey = "Icon.Account";
    [ObservableProperty] private string? _emoji;
    [ObservableProperty] private string? _avatarIcon;
    [ObservableProperty] private string _draft = "";
    [ObservableProperty] private string _byteCounter = "";
    [ObservableProperty] private bool _overLimit;
    [ObservableProperty] private bool _canLoadOlder;
    [ObservableProperty] private MessageItemViewModel? _replyingTo;
    [ObservableProperty] private bool _showMentions;
    [ObservableProperty] private bool _canPost = true;
    [ObservableProperty] private string? _banner;
    [ObservableProperty] private bool _isRoomSignedIn;
    [ObservableProperty] private bool _isEmpty;
    /// <summary>Pinned at the top of the chat list (this PC only).</summary>
    [ObservableProperty] private bool _isPinned;
    /// <summary>Marked unread while on screen: it stays unread until the chat is opened again.</summary>
    [ObservableProperty] private bool _isMarkedUnread;

    public bool IsDirect => Kind == ConversationKind.Direct;
    public bool IsChannel => Kind == ConversationKind.Channel;
    public bool IsRoom => Kind == ConversationKind.Room;
    public int MaxBytes => Kind == ConversationKind.Channel ? Core.Messages.MaxChannelMessageBytes : MessageService.MaxDirectMessageBytes;

    /// <summary>Reports a local composer send and the number of newly received rows, respectively.</summary>
    public event Action<bool, int>? MessagesAppended;
    public event Action<MessageItemViewModel>? RevealRequested;
    public MessageItemViewModel? SearchMatch { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HeaderSubtitle))] private bool _advancedMode;
    [ObservableProperty] private double _chatFontSize;
    [ObservableProperty] private Avalonia.Thickness _bubbleMargin;
    [ObservableProperty] private double _receptionPanelWidth;
    private bool _logging;

    partial void OnAdvancedModeChanged(bool value)
    {
        foreach (var message in Messages) message.RefreshAdvancedContent();
        if (_active && Core.Settings.Current.AdvancedMode != value)
            Core.Settings.Update(s => s.AdvancedMode = value);
    }

    private void OnDisplayChanged() => Ui(ReadDisplaySettings);
    private void ReadDisplaySettings()
    {
        var settings = Core.Settings.Current;
        AdvancedMode = settings.AdvancedMode;
        ChatFontSize = Math.Clamp(settings.ChatFontSize, 11, 28);
        var spacing = Math.Clamp(settings.BubbleSpacing, 0, 24);
        BubbleMargin = new Avalonia.Thickness(0, 0, 0, settings.CompactLayout ? spacing * 0.5 : spacing);
        ReceptionPanelWidth = Math.Clamp(settings.ReceptionPanelWidth, 330, 620);
        if (_active && IsChannel) UpdateRepeatPrompt();
        if (_logging == settings.RxLogEnabled) return;
        _logging = settings.RxLogEnabled;
        if (_active && IsBeaconChannel) ScheduleBeacon();
    }

    internal void RevealMessage(string id)
    {
        if (!_active || _retired) return;
        CloseFind();
        CloseInspection();
        if (!Messages.Any(m => m.Id == id) && CanLoadOlder)
        {
            // The global search scans the last 5,000 rows. Only instantiate bubbles up to
            // the match, with a few earlier messages for context, on an explicit jump.
            const int limit = MC1.Core.Data.AppDatabase.WorkspaceHistoryDepth;
            var depth = Core.Db.ChatMessageDepth(_radioId, Key, id);
            if (depth > 0)
            {
                _limit = Math.Max(_limit, Math.Min(limit, depth + 10));
                LoadHistoryPage();
            }
        }
        HighlightMessage(id);
    }

    private void HighlightMessage(string id)
    {
        ClearSearchMatch();
        SearchMatch = Messages.FirstOrDefault(m => m.Id == id);
        if (SearchMatch is { } match)
        {
            match.IsHighlighted = true;
            RevealRequested?.Invoke(match);
        }
        else _main.ShowToast(Title, L.T("This message is no longer available."));
    }

    internal void ClearSearchMatch()
    {
        if (SearchMatch is { } match) match.IsHighlighted = false;
        SearchMatch = null;
    }

    /// <summary>Background and colours chosen for this chat (null = app theme).</summary>
    [ObservableProperty] private ChatAppearance? _appearance;

    private void RefreshAppearance() => Appearance = ChatAppearance.From(ChatThemes.Effective(Key));
    private void OnThemesChanged() => Ui(RefreshAppearance);

    [RelayCommand]
    private async Task CustomizeAppearance()
    {
        await AppHost.Dialogs.ShowDialog(new ChatAppearanceViewModel(Key, L.F("Appearance · {0}", Title)), L.T("Chat appearance"), 860, 700);
    }

    public void Activate(bool visible)
    {
        _active = true;
        _handler = OnDataChanged;
        Core.DataChanged += _handler;
        ChatThemes.Changed += OnThemesChanged;
        Core.Settings.Changed += OnDisplayChanged;
        // Also when the UI is rebuilt (language change) without this chat being closed: keep what was typed.
        Track(_unhook ??= () => { SaveDraft(); Unhook(); });
        SetOpen(visible);
        foreach (var e in Core.Settings.Current.RecentEmoji.Take(6)) QuickEmoji.Add(e);
    }

    public void Deactivate()
    {
        LeavingChat?.Invoke();
        SaveDraft();
        // A later debounced save from this (closed) chat must not overwrite what a newer view of it saves.
        _retired = true;
        _unreadHeld = false;
        _active = false;
        Unhook();
        if (_unhook is not null) Untrack(_unhook);
        Core.Messages.SetConversationOpen(Key, false);
    }

    private Action? _unhook;

    private void Unhook()
    {
        _active = false;
        CloseFind();
        UpdateRepeatPrompt();
        StopBeacon();
        if (_handler is not null) Core.DataChanged -= _handler;
        ChatThemes.Changed -= OnThemesChanged;
        Core.Settings.Changed -= OnDisplayChanged;
    }

    public void SetOpen(bool open, bool forReplay = false)
    {
        bool returning = open && !_open;
        bool fromReplay = returning && _coveredByReplay;
        if (_open && !open) LeavingChat?.Invoke();
        // A full-screen replay temporarily covers this chat. Pause reads and
        // network activity as usual but keep the mounted inspector and its scroll.
        _coveredByReplay = !open && forReplay;
        _open = open;
        if (!open) CloseFind();
        UpdateRepeatPrompt();
        if (open) ScheduleBeacon();
        else StopBeacon();
        // A chat marked unread while on screen doesn't count as seen until it is opened again.
        var displayed = open && _active && !_unreadHeld && _radioId == Core.RadioId;
        Core.Messages.SetConversationOpen(Key, displayed, _followingLatest);
        // Restore the boundary even if the user was reading older messages.
        var unread = 0;
        if (displayed)
            unread = Channel is { } channel && Core.Messages.IsConversationOpen(Key) && !Core.IsInitialSyncRunning
                ? Core.Db.OpenChannelForReading(channel.RadioId, channel.Idx)
                : Core.Messages.UnreadCount(Key);
        if (unread > 0)
        {
            // A newly selected chat already loaded this page. Reuse its divider
            // unless more messages arrived while it was prepared in the background.
            if (unread != _loadedUnread || !HasNewDivider) LoadMessages(unread);
            else if (CanReadLatest)
            {
                MarkCaughtUp();
                DividerPlaced?.Invoke(0);
            }
        }
        if (returning && _active && SearchMatch == null && ReadingPosition is { } saved)
        {
            // The replay overlays the existing viewport. Re-priming its virtual
            // list here forces layout of a page that is already in place.
            if (fromReplay && unread == 0 && !HasNewDivider && saved.Id is null &&
                InspectedMessage is { } current && current.Id == saved.SelectedId && _followingLatest)
                return;
            if (!InspectionOpen && saved.SelectedId != null && Messages.FirstOrDefault(m => m.Id == saved.SelectedId) is { } selected)
                _ = LoadReception(selected, restoring: true);
            ReadingRestored?.Invoke();
        }
    }

    private bool _open;
    private bool _coveredByReplay;
    private bool _unreadHeld;
    private bool _retired;
    private bool _followingLatest = true;
    private bool _readingQueue;
    [ObservableProperty] private bool _showCatchUp;
    [ObservableProperty] private string _catchUpLabel = "";

    internal void RefreshCatchUp(bool start = false)
    {
        if (start) _readingQueue = true;
        if (!_readingQueue) return;
        ShowCatchUp = _followingLatest && !_unreadHeld && _radioId == Core.RadioId && !_retired;
        if (!ShowCatchUp) return;
        var queue = HomeViewModel.UnreadQueue(_main.Chats.AllItems).Where(row => row.Key != Key).ToArray();
        CatchUpLabel = queue.Length > 0
            ? L.F("Next unread ({0}) · {1}", queue.Length, queue[0].Title)
            : L.T("Back to Home");
    }

    [RelayCommand]
    private void NextUnread()
    {
        if (ShowCatchUp && _active && _open && _main.Chats.Active == this)
            _main.Chats.BeginCatchUp(_radioId, exclude: Key);
    }
    private int _loadedUnread;

    internal void ReadFromDivider()
    {
        // Opening the conversation acknowledges its backlog. Keep the marker
        // above the same text while the reader is still going through it.
        _keepDivider = true;
        SetFollowingLatest(false);
    }

    internal void SetFollowingLatest(bool following)
    {
        if (!_active || !_open || _followingLatest == following || _radioId != Core.RadioId) return;
        _followingLatest = following;
        RefreshCatchUp();
        if (_unreadHeld) return;
        Core.Messages.SetConversationOpen(Key, true, following);
        if (!CanReadLatest) return;
        _keepDivider = false;
        if (Core.Messages.IsUnread(Key)) MarkCaughtUp();
    }

    private bool CanReadLatest => _active && _open && !_unreadHeld && _radioId == Core.RadioId &&
                                  Core.Messages.IsSeenOnArrival(Key);

    private void MarkCaughtUp()
    {
        _loadedUnread = 0;
        _keepDivider = false;
        Core.Messages.MarkRead(Key);
    }

    /// <summary>The user marked this chat unread while it is on screen: keep it unread (new messages count too).</summary>
    public void HoldUnread()
    {
        if (!_active) return;
        _unreadHeld = true;
        RefreshCatchUp();
        IsMarkedUnread = true;
        Core.Messages.SetConversationOpen(Key, false);
    }

    /// <summary>The chat was opened again (its row clicked, a message sent): it counts as read from now on.</summary>
    public void ReleaseUnreadHold()
    {
        if (!_unreadHeld) return;
        _unreadHeld = false;
        RefreshCatchUp();
        IsMarkedUnread = false;
        SetOpen(_open);
    }

    /// <summary>Id of the first message the user hadn't seen when the chat was opened / came back into view.</summary>
    private string? _dividerId;
    private MessageItemViewModel? _dividerRow;

    /// <summary>Count only new rows here. The unread total may include rows already displayed while inactive.</summary>
    public event Action<int>? DividerPlaced;
    // Capture a viewport before the collection or its unread divider changes height.
    internal event Action? HistoryChanging;

    [ObservableProperty] private bool _hasNewDivider;

    /// <summary>Removes the "New messages" line (e.g. after the user sends a message).</summary>
    public void ClearDivider()
    {
        if (_dividerId is null) return;
        _dividerId = null;
        _keepDivider = false;
        SetDividerRow(null);
    }

    private void SetDividerRow(MessageItemViewModel? row)
    {
        if (ReferenceEquals(_dividerRow, row)) return;
        HistoryChanging?.Invoke();
        if (_dividerRow is not null) _dividerRow.ShowNewDivider = false;
        _dividerRow = row;
        if (row is not null) row.ShowNewDivider = true;
        HasNewDivider = row is not null;
    }

    private void OnDataChanged(DataChange c)
    {
        if (!_active) return;
        switch (c.Kind)
        {
            case DataKind.RxLog when IsBeaconChannel:
                Ui(ScheduleBeacon);
                break;
            case DataKind.Messages when c.Key == Key || c.Key is null:
            case DataKind.RoomMessages when Room is not null && c.Key == Room.Id:
            case DataKind.Reactions:
            case DataKind.Repeats:
                _reload.Trigger();
                break;
            case DataKind.Contacts or DataKind.Channels or DataKind.Sessions or DataKind.Radio:
                Ui(() => { _mentionNames = null; RefreshHeader(); UpdateRepeatPrompt(); ScheduleBeacon(); });
                break;
            case DataKind.Conversations:
                // E.g. the radio's message backlog finished syncing: unread messages here get their "New messages" line.
                Ui(() =>
                {
                    if (!_active) return;
                    IsPinned = Core.Messages.IsPinned(Key);
                    if (CanReadLatest && Core.Messages.UnreadCount(Key) > 0) _reload.Trigger();
                });
                break;
        }
    }

    private void RefreshHeader()
    {
        if (_retired) return;
        switch (Kind)
        {
            case ConversationKind.Direct:
                Contact = Core.Db.GetContact(Contact!.Id) ?? Contact;
                Title = Contact.DisplayName;
                var route = Contact.IsFloodRouted ? L.T("flood routing") : Contact.HopCount == 0 ? L.T("direct") : L.Plural(Contact.HopCount, "{0} hop", "{0} hops");
                Subtitle = $"{Formatters.TypeName(Contact.ContactType)} · {route} · {L.F("heard {0}", Formatters.AgoMs(Math.Max(Contact.LastHeard, Contact.LastAdvert * 1000)))}";
                AvatarText = Formatters.Initials(Contact.DisplayName);
                Emoji = Formatters.AvatarEmoji(Contact.DisplayName);
                AvatarIcon = null;
                AvatarColor = Formatters.ColorFor(Contact.PublicKeyHex);
                IconKey = Formatters.ContactIcon(Contact.ContactType);
                CanPost = Contact.ContactType != ContactType.Repeater;
                Banner = Contact.ContactType == ContactType.Repeater ? L.T("Repeaters don't accept messages. Use Manage to administer this node.") : null;
                break;
            case ConversationKind.Channel:
                var previous = Channel!;
                var current = !_active ? previous : Core.RadioId is { } rid ? Core.Db.GetChannel(rid, previous.Idx) : null;
                if (current is null || current.RadioId != previous.RadioId || current.Id != previous.Id ||
                    !current.Secret.AsSpan().SequenceEqual(previous.Secret))
                {
                    _main.Chats.RebindChannel(this, current);
                    return;
                }
                Channel = current;
                _beaconEligible = BeaconChatLocal.IsEligible(Channel);
                OnPropertyChanged(nameof(IsBeaconChannel));
                OnPropertyChanged(nameof(ConversationDetails));
                Title = Channel!.DisplayName;
                Subtitle = (Channel.IsPublic ? L.T("Public channel") : Channel.IsHashtag ? L.T("Hashtag channel") : L.T("Private channel")) + " · " + L.F("slot {0}", Channel.Idx)
                           + (Channel.FloodScope is { } fs ? " · " + L.F("scope {0}", fs == "all" ? L.T("all regions") : fs.Replace("region:", "")) : "");
                AvatarText = Channel.IsHashtag ? "#" : Formatters.Initials(Channel.DisplayName);
                AvatarColor = Channel.IsPublic ? "#22A559" : Formatters.ColorFor(Channel.Secret.ToHex());
                IconKey = Channel.IsPublic ? "Icon.Earth" : Channel.IsHashtag ? "Icon.Pound" : "Icon.Lock";
                Emoji = null;
                AvatarIcon = IconKey;
                CanPost = Channel.Secret.Any(b => b != 0);
                Banner = CanPost ? null : L.T("History only. Connect your radio and sync channels to restore this channel’s key.");
                break;
            case ConversationKind.Room:
                Room = Core.Db.GetRemoteSession(Room!.Id) ?? Room;
                Title = Room.Name;
                IsRoomSignedIn = Room.IsConnected;
                Subtitle = !Room.IsConnected ? L.T("Room · not signed in") : Room.PermissionLevel switch
                {
                    RoomPermission.Admin => L.T("Room · signed in (admin)"),
                    RoomPermission.ReadWrite => L.T("Room · signed in (member)"),
                    _ => L.T("Room · signed in (read-only)"),
                };
                AvatarText = Formatters.Initials(Room.Name);
                AvatarColor = "#F59E0B";
                IconKey = "Icon.ForumOutline";
                Emoji = Formatters.AvatarEmoji(Room.Name);
                AvatarIcon = IconKey;
                CanPost = Room.IsConnected && Room.CanPost;
                Banner = !Room.IsConnected ? L.T("You're not signed in to this room. Sign in to receive new posts.") : !Room.CanPost ? L.T("You have read-only access.") : null;
                break;
        }
        IsPinned = Kind switch
        {
            ConversationKind.Direct => Contact!.IsPinned,
            ConversationKind.Channel => Channel!.IsPinned,
            _ => Room!.IsPinned,
        };
        UpdateCounter();
    }

    public void LoadMessages() => LoadMessages(null);

    private void LoadMessages(int? knownUnread, bool sentHere = false, bool initial = false)
    {
        if (_retired || (Channel is { } activeChannel && activeChannel.RadioId != Core.RadioId)) return;
        var unread = knownUnread ?? Core.Messages.UnreadCount(Key);
        // Make sure every unread message is loaded so the "New messages" line can sit above the first of them.
        if (unread > 0) _limit = Math.Max(_limit, Math.Min(unread + 30, 5000));
        // The same rows arrive on every receipt, reaction and message. Reuse their
        // bubbles so we don't tokenize text or start image/URL loads a second time.
        int previousCount = Messages.Count, received = 0;
        var items = new List<MessageItemViewModel>(Math.Max(_limit, previousCount));
        Dictionary<string, MessageItemViewModel>? shown = null;
        // Receipts and appends normally preserve order. Index the old window only
        // when a page boundary, deletion or out-of-order arrival shifts rows.
        MessageItemViewModel? Existing(string id)
        {
            if (items.Count < previousCount && Messages[items.Count].Id == id) return Messages[items.Count];
            if (previousCount == 0) return null;
            return (shown ??= Messages.ToDictionary(m => m.Id)).GetValueOrDefault(id);
        }
        void AddItem(MessageItemViewModel item, MessageItemViewModel? existing)
        {
            if (existing is null && !item.IsOutgoing) received++;
            items.Add(item);
        }
        void AddMessages(IReadOnlyList<MessageRecord> records)
        {
            CanLoadOlder = records.Count >= _limit;
            foreach (var record in records)
            {
                var existing = Existing(record.Id);
                AddItem(MessageItemViewModel.From(record, this, existing), existing);
            }
        }
        switch (Kind)
        {
            case ConversationKind.Direct:
                AddMessages(Core.Db.GetDirectMessages(Contact!.Id, _limit, includePreviewImages: false));
                break;
            case ConversationKind.Channel when Core.RadioId is { } rid:
                AddMessages(Core.Db.GetChannelMessages(rid, Channel!.Idx, _limit, includePreviewImages: false));
                break;
            case ConversationKind.Room:
                var rms = Core.Db.GetRoomMessages(Room!.Id, _limit);
                CanLoadOlder = rms.Count >= _limit;
                foreach (var record in rms)
                {
                    var existing = Existing(record.Id);
                    AddItem(MessageItemViewModel.From(record, this, existing), existing);
                }
                break;
        }
        // Group the final window, including any earlier bubbles retained across a page boundary.
        // Before the first bind we can construct the full collection with a
        // single copy. Later merges preserve existing bindings and scroll anchors.
        if (initial) _window.ResetTo(items);
        var appended = !initial && Merge(items);
        _mentionNames = null;
        DateTime? lastDay = null;
        string? lastSender = null;
        DateTimeOffset lastTime = DateTimeOffset.MinValue;
        foreach (var i in Messages)
        {
            var day = i.Time.LocalDateTime.Date;
            i.DayHeader = lastDay != day ? Formatters.DayHeader(i.Time) : null;
            i.ShowSender = i.CanShowSender && (i.DayHeader is not null || lastSender != i.SenderKey || (i.Time - lastTime).TotalMinutes > 10);
            lastDay = day;
            lastSender = i.SenderKey;
            lastTime = i.Time;
        }
        // "New messages" line: above the oldest of the last `unread` received messages (like the iPhone app).
        _loadedUnread = _unreadHeld ? 0 : unread;
        if (unread > 0 && !_unreadHeld && !sentHere)
        {
            // The unread ones are the most recently *received* messages; messages the radio kept while the app was
            // closed are sorted by when they were sent, so they may sit above older ones. The line goes above the
            // first of them in the chat.
            string? id;
            if (unread == 1)
                id = items.Where(i => !i.IsOutgoing).MaxBy(i => i.ReceivedAt)?.Id;
            else
            {
                var newest = items.Where(i => !i.IsOutgoing).OrderByDescending(i => i.ReceivedAt)
                    .Take(unread).Select(i => i.Id).ToHashSet();
                id = items.FirstOrDefault(i => newest.Contains(i.Id))?.Id;
            }
            if (id is not null && id != _dividerId)
            {
                // A delayed packet can extend the unread range upwards. A
                // newer arrival should not steal the current reading marker.
                var oldIndex = _dividerId is null ? -1 : items.FindIndex(i => i.Id == _dividerId);
                var newIndex = items.FindIndex(i => i.Id == id);
                if (oldIndex < 0 || !_keepDivider || newIndex < oldIndex) _dividerId = id;
            }
            _keepDivider = true;
        }
        SetDividerRow(_dividerId is null ? null : Messages.FirstOrDefault(i => i.Id == _dividerId));
        if (LatestBeaconMatch is { } latest && !Messages.Contains(latest)) LatestBeaconMatch = null;
        if (InspectedMessage is { } selected && !Messages.Contains(selected)) CloseInspection();
        if (SearchMatch is { } match && !Messages.Contains(match)) ClearSearchMatch();
        ScheduleBeacon();
        IsEmpty = Messages.Count == 0;
        UpdateRepeatPrompt();
        if (Finding && !_loadingHistory && (appended || items.Count != previousCount)) QueueFind();
        // The backlog the radio kept while the app was closed stays unread until it has all arrived.
        var caughtUp = unread > 0 && CanReadLatest;
        if (caughtUp) MarkCaughtUp();
        if (_loadingHistory) return;
        var arriving = appended ? received : 0;
        // A simultaneous arrival or a fast sender clock can sort another row
        // after our send. A refresh may even have loaded our row already.
        if (sentHere) MessagesAppended?.Invoke(true, arriving);
        else if (caughtUp && HasNewDivider) DividerPlaced?.Invoke(arriving);
        else if (appended) MessagesAppended?.Invoke(false, arriving);
    }

    // Preserve the earliest boundary during an unread backlog or active reading.
    private bool _keepDivider;

    private bool Merge(List<MessageItemViewModel> items)
    {
        // Receipt refreshes with unchanged rows should not queue a placement.
        if (Messages.Count == items.Count && Messages.SequenceEqual(items)) return false;
        HistoryChanging?.Invoke();
        // Messages deleted: take their bubbles out and keep the rest (and the scroll position) as they are.
        if (items.Count < Messages.Count && items.Count > 0 && IsSubsequence(items, Messages))
        {
            var keep = items.ToHashSet();
            for (var k = Messages.Count - 1; k >= 0; k--)
                if (!keep.Contains(Messages[k])) Messages.RemoveAt(k);
            return false;
        }
        // A busy chat (more messages than one page): each new message moves the page of newest messages on by one, so
        // the page starts further down the list on screen. Keep the bubbles already shown (the older ones stay
        // visible) and just add the new ones — rebuilding them all made new messages take a couple of seconds to appear.
        if (items.Count > 0 && Messages.Count > 0 && Messages[0] != items[0])
        {
            var start = Messages.IndexOf(items[0]);
            var overlap = start > 0 ? Messages.Count - start : 0;
            if (start > 0 && overlap <= items.Count && Enumerable.Range(0, overlap).All(k => Messages[start + k] == items[k]))
            {
                var added = false;
                for (var k = overlap; k < items.Count; k++) { Messages.Add(items[k]); added = true; }
                // Bound automatic growth on an unattended public channel. Respect
                // a larger window if the user explicitly loaded older history.
                var limit = Math.Max(_limit, 5000);
                while (Messages.Count > limit) Messages.RemoveAt(0);
                // Load as many as are shown from now on, so the next change lines up from the first message.
                _limit = Math.Max(_limit, Messages.Count);
                return added;
            }
        }
        if (Messages.Count >= items.Count || !Messages.SequenceEqual(items.Take(Messages.Count)))
        {
            // A radio drain may deliver an older packet after a newer one. Preserve
            // realized rows outside the change instead of tearing down the entire thread.
            int prefix = 0, suffix = 0;
            int shared = Math.Min(Messages.Count, items.Count);
            while (prefix < shared && Messages[prefix] == items[prefix]) prefix++;
            while (suffix < shared - prefix && Messages[^(suffix + 1)] == items[^(suffix + 1)]) suffix++;
            if (prefix + suffix > 0 && Math.Max(Messages.Count, items.Count) - prefix - suffix <= 24)
            {
                for (int k = Messages.Count - suffix - 1; k >= prefix; k--) Messages.RemoveAt(k);
                for (int k = prefix; k < items.Count - suffix; k++) Messages.Insert(k, items[k]);
            }
            else
            {
                _window.ResetTo(items);
            }
            return true;
        }
        var appended = false;
        for (var k = Messages.Count; k < items.Count; k++) { Messages.Add(items[k]); appended = true; }
        return appended;
    }

    private static bool IsSubsequence(List<MessageItemViewModel> items, IList<MessageItemViewModel> shown)
    {
        var j = 0;
        for (var k = 0; k < shown.Count && j < items.Count; k++)
            if (shown[k] == items[j]) j++;
        return j == items.Count;
    }

    [RelayCommand]
    private void LoadOlder()
    {
        _limit += PageSize;
        LoadHistoryPage();
    }

    private bool _loadingHistory;
    private void LoadHistoryPage()
    {
        _loadingHistory = true;
        try { LoadMessages(); }
        finally { _loadingHistory = false; }
    }

    // MARK: Composing

    private readonly InputHistory _sent = new();

    // Use the outgoing bubbles already loaded for this conversation. Do not duplicate the message database.
    private IEnumerable<string> SentLines()
    {
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            var m = Messages[i];
            if (m.IsOutgoing && !m.IsMecp && !CommandHistory.SensitiveChat(m.Body)) yield return m.Body;
        }
    }

    internal InputEntry? Recall(bool older, int caret)
    {
        if (_retired || _radioId != (Core.RadioId ?? "") || ShowMentions || !CanPost) return null;
        var entry = _sent.Move(older, Draft ?? "", caret, SentLines());
        if (entry is { } line)
        {
            Draft = line.Text;
            if (older || _sent.Browsing) ShowMentions = false;
        }
        return entry;
    }

    partial void OnDraftChanged(string value)
    {
        _sent.Edited(value);
        UpdateCounter();
        UpdateMentions();
        // Kept as it's typed (like the iPhone app), so it survives leaving the chat, a lost connection or a crash.
        if (!_loadingDraft) _draftSave.Trigger();
    }

    partial void OnReplyingToChanged(MessageItemViewModel? value) => UpdateCounter();

    private string OutgoingText()
    {
        var text = (Draft ?? "").Trim();
        return ReplyingTo is { } sender ? MentionUtilities.WithReplyMention(sender.SenderDisplay, text) : text;
    }

    private void UpdateCounter()
    {
        var bytes = OutgoingText().Utf8Length();
        var max = MaxBytes;
        OverLimit = bytes > max;
        ByteCounter = bytes > max * 0.7 ? $"{bytes}/{max}" : "";
    }

    private static bool ValidMention(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.IndexOfAny(['[', ']', '\r', '\n']) < 0;

    private IEnumerable<string> MentionNames()
    {
        if (IsChannel)
            for (var i = Messages.Count - 1; i >= 0; i--)
                if (Messages[i] is { IsOutgoing: false, SenderName: { } name }) yield return name;
        foreach (var contact in Core.Contacts.GetAll())
            if (contact.ContactType == ContactType.Chat) yield return contact.Name;
    }

    // Within each tier keep the latest speakers first. Don't build or sort a full
    // contacts list on every keystroke.
    internal static string[] RankMentions(IEnumerable<string> names, string query)
    {
        const int limit = 8;
        var prefix = new List<string>(limit);
        var contains = new List<string>(limit);
        foreach (var name in names)
        {
            if (!ValidMention(name)) continue;
            if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                if (!prefix.Contains(name, StringComparer.OrdinalIgnoreCase)) prefix.Add(name);
                if (prefix.Count == limit) break;
            }
            else if (contains.Count < limit && name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                     !contains.Contains(name, StringComparer.OrdinalIgnoreCase))
                contains.Add(name);
        }
        return [.. prefix, .. contains.Take(limit - prefix.Count)];
    }

    private void UpdateMentions()
    {
        var q = MentionUtilities.DetectActiveMention(Draft ?? "");
        if (q is null || Kind == ConversationKind.Direct && Contact is null)
        {
            _mentionNames = null;
            ShowMentions = false;
            if (MentionSuggestions.Count != 0) MentionSuggestions = [];
            return;
        }
        _mentionNames ??= MentionNames().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var results = RankMentions(_mentionNames, q);
        if (!MentionSuggestions.SequenceEqual(results)) MentionSuggestions = results;
        MentionIndex = 0;
        ShowMentions = results.Length != 0;
    }

    [RelayCommand]
    private void InsertMention(string name)
    {
        var text = Draft ?? "";
        if (MentionUtilities.DetectActiveMention(text) is not { } query || !ValidMention(name)) return;
        Draft = text[..(text.Length - query.Length - 1)] + MentionUtilities.CreateMention(name) + " ";
        ShowMentions = false;
        FocusComposerRequested?.Invoke();
    }

    [RelayCommand]
    private async Task Send()
    {
        if (_retired || _radioId != (Core.RadioId ?? "")) return;
        var text = OutgoingText();
        if (text.Length == 0 || !CanPost) return;
        CloseFind();
        if (text.Utf8Length() > MaxBytes)
        {
            await AppHost.Dialogs.ShowError(L.T("Message too long"), L.F("Messages can be at most {0} bytes here. Emoji and accented letters use more than one byte.", MaxBytes));
            return;
        }
        if (!Core.IsConnected)
        {
            await AppHost.Dialogs.ShowError(L.T("Not connected"), L.T("Connect to your radio to send messages."));
            return;
        }
        await Guard(async () =>
        {
            switch (Kind)
            {
                case ConversationKind.Direct: Core.Messages.QueueDirectMessage(Contact!, text, ReplyingTo?.Id); break;
                case ConversationKind.Channel: Core.Messages.QueueChannelMessage(Channel!.Idx, text, Channel.Id, ReplyingTo?.Id); break;
                case ConversationKind.Room: Core.Rooms.Post(Room!, text); break;
            }
            Draft = "";
            ReplyingTo = null;
            SaveDraft();
            ReleaseUnreadHold();
            ClearDivider();
            // It's saved already: show it right away rather than after the change notification's short delay.
            LoadMessages(null, sentHere: true);
            await Task.CompletedTask;
        }, L.T("Send"));
    }

    [RelayCommand]
    private void CancelReply() => ReplyingTo = null;

    [RelayCommand]
    public void AppendEmoji(string emoji) => Draft = (Draft ?? "") + emoji;

    [RelayCommand]
    private Task OpenLink(LinkDetector.Token token) => HandleLinkAsync(token);

    private readonly Debouncer _draftSave;
    private bool _loadingDraft;
    /// <summary>What is stored for this chat (compared with the text, not with a record read when the chat opened).</summary>
    private string? _savedDraft;

    private void LoadDraft()
    {
        _savedDraft = Kind switch
        {
            ConversationKind.Direct => Contact?.DraftText,
            ConversationKind.Channel => Channel?.DraftText,
            _ => Room?.DraftText,
        };
        _loadingDraft = true;
        try { Draft = _savedDraft ?? ""; }
        finally { _loadingDraft = false; }
    }

    /// <summary>Stores the unsent text (an empty box clears it). Does nothing once this chat was closed.</summary>
    public void SaveDraft()
    {
        if (_retired) return;
        var draft = _sent.DraftForSave(Draft ?? "");
        var d = string.IsNullOrWhiteSpace(draft) ? null : draft;
        if (d == _savedDraft) return;
        switch (Kind)
        {
            case ConversationKind.Direct when Contact is not null: Core.Db.SetContactDraft(Contact.Id, d); break;
            case ConversationKind.Channel when Channel is not null:
                // A radio sync can replace a slot before this view's delayed save runs.
                if (Core.Db.GetChannel(Channel.RadioId, Channel.Idx) is not { } current ||
                    current.Id != Channel.Id || !current.Secret.AsSpan().SequenceEqual(Channel.Secret)) return;
                Core.Db.SetChannelDraft(Channel.RadioId, Channel.Idx, d);
                break;
            case ConversationKind.Room when Room is not null: Core.Rooms.SaveDraft(Room, d); break;
            default: return;
        }
        var listed = (_savedDraft is null) != (d is null);
        _savedDraft = d;
        // A DM with only a draft is listed in Chats (and leaves the list when the draft is cleared).
        if (listed) Core.Notify(DataKind.Conversations);
    }

    // MARK: Message actions

    [RelayCommand]
    private void Reply(MessageItemViewModel m)
    {
        CloseFind();
        ReplyingTo = m;
        FocusComposerRequested?.Invoke();
    }

    public event Action? FocusComposerRequested;

    [RelayCommand]
    private async Task React(ReactionRequest req)
    {
        bool Ready() => _active && _open && !_retired && CanPost && !Core.Messages.ScreenLocked &&
            _radioId == Core.RadioId && !req.Message.IsPending && !req.Message.IsFailed &&
            Messages.Contains(req.Message);
        if (req.Message.Record is not { } rec || !Ready()) return;
        if (!Core.IsConnected || Core.Session is not { } session)
        {
            await AppHost.Dialogs.ShowError(L.T("Not connected"), L.T("Connect to your radio to react."));
            return;
        }

        var channel = Channel;
        var contact = Contact;
        if (!await AppHost.Dialogs.Confirm(L.F("Send {0} to {1}?", req.Emoji, Title),
                L.F("This reaction to {0} will go over the radio.", req.Message.SenderDisplay), L.T("Send"))) return;
        await Guard(async () =>
        {
            // A channel slot or the connected radio can change while the dialog is open.
            if (!Ready() || !Core.IsConnected || Core.Session != session ||
                Core.Db.GetMessage(rec.Id) is not { } current || current.RadioId != _radioId ||
                current.ChannelIndex != rec.ChannelIndex || current.ContactId != rec.ContactId ||
                current.Text != rec.Text || current.WireTimestamp != rec.WireTimestamp ||
                !(channel is not null && rec.ChannelIndex == channel.Idx &&
                  Core.Db.GetChannel(_radioId, channel.Idx) is { } slot && slot.Id == channel.Id &&
                  slot.Secret.AsSpan().SequenceEqual(channel.Secret) ||
                  contact is not null && rec.ContactId == contact.Id &&
                  Core.Db.GetContact(contact.Id) is { } peer && peer.RadioId == _radioId &&
                  peer.PublicKey.AsSpan().SequenceEqual(contact.PublicKey)))
            {
                _main.ShowToast(L.T("Reaction not sent"), L.T("Open the message again and check your connection."));
                return;
            }
            await Core.Messages.SendReactionAsync(current, req.Emoji);
        }, L.T("Reaction"));
        QuickEmoji.Clear();
        foreach (var e in Core.Settings.Current.RecentEmoji.Take(6)) QuickEmoji.Add(e);
    }

    [RelayCommand]
    private async Task Copy(MessageItemViewModel m) => await AppHost.Dialogs.CopyToClipboard(m.Text);

    [RelayCommand]
    private void Resend(MessageItemViewModel m)
    {
        if (m.RoomRecord is { } rr) { Core.Rooms.Retry(rr); return; }
        if (m.Record is not { } rec) return;
        if (rec.ChannelIndex is not null)
        {
            _dismissedSend = rec.Id;
            UpdateRepeatPrompt();
            Core.Messages.ResendChannel(rec.Id);
        }
        else Core.Messages.ResendDirect(rec.Id);
    }

    [RelayCommand]
    private async Task Delete(MessageItemViewModel m)
    {
        if (m.Record is { } rec && await AppHost.Dialogs.Confirm(L.T("Delete message?"), L.T("This removes the message from this PC only."), L.T("Delete"), true))
        {
            // One fewer loaded: the next load keeps the same messages (it doesn't pull an older one in and redraw).
            if (Messages.Any(x => x.Id == rec.Id)) _limit = Math.Max(1, _limit - 1);
            Core.Messages.DeleteMessage(rec);
        }
    }

    // MARK: Chat actions (pin, read state)

    [RelayCommand]
    private async Task TogglePin()
    {
        var pinned = Core.Messages.IsPinned(Key);
        await Guard(() => { Core.Messages.SetPinned(Key, !pinned); return Task.CompletedTask; });
        IsPinned = Core.Messages.IsPinned(Key);
    }

    /// <summary>"Mark as unread" from the chat's menu: it stays unread (and counts in the totals) until opened again.</summary>
    [RelayCommand]
    private async Task MarkUnread()
    {
        await Guard(() => { Core.Messages.SetReadState(Key, false); return Task.CompletedTask; });
        HoldUnread();
    }

    [RelayCommand]
    private void MarkRead()
    {
        ReleaseUnreadHold();
        Core.Messages.MarkRead(Key);
    }

    [RelayCommand]
    private async Task ShowDetails(MessageItemViewModel m) =>
        await AppHost.Dialogs.ShowDialog(new MessageDetailsViewModel(m), L.T("Message details"), 520, 560);

    [RelayCommand]
    private async Task BlockSender(MessageItemViewModel m)
    {
        if (m.SenderName is not { } name) return;
        if (!await AppHost.Dialogs.Confirm(L.F("Block {0}?", name), L.T("Messages from this sender will be hidden on all channels. You can unblock them in Contacts ▸ Blocked."), L.T("Block"), true)) return;
        Core.Contacts.BlockChannelSender(name);
        LoadMessages();
    }

    [RelayCommand]
    private void MentionSender(MessageItemViewModel m)
    {
        if (!CanPost || m.Conversation != this || m.SenderName is not { } n || !ValidMention(n)) return;
        Draft = MentionUtilities.AppendMention(n, Draft ?? "");
        FocusComposerRequested?.Invoke();
    }

    [RelayCommand]
    private async Task OpenInfo()
    {
        switch (Kind)
        {
            case ConversationKind.Direct:
                _main.Navigate(Page.Contacts);
                _main.Contacts.Select(Contact!.Id);
                break;
            case ConversationKind.Channel:
                await AppHost.Dialogs.ShowDialog(new ChannelInfoViewModel(Channel!), L.T("Channel info"), 520, 640);
                RefreshHeader();
                break;
            case ConversationKind.Room:
                await AppHost.Dialogs.ShowDialog(new RoomInfoViewModel(Room!), L.T("Room info"), 520, 560);
                RefreshHeader();
                break;
        }
    }

    [RelayCommand]
    private async Task SignInToRoom()
    {
        var contact = Core.Db.GetContactByKey(Room!.RadioId, Room.PublicKey);
        if (contact is null) { await AppHost.Dialogs.ShowError(L.T("Room not found"), L.T("This room is no longer in your radio's contacts.")); return; }
        await RoomLoginFlow.JoinAsync(contact);
        RefreshHeader();
    }

    [RelayCommand]
    private async Task ClearHistory()
    {
        if (!await AppHost.Dialogs.Confirm(L.T("Clear history?"), L.T("Delete all messages in this conversation from this PC?"), L.T("Clear"), true)) return;
        switch (Kind)
        {
            case ConversationKind.Direct: Core.Db.ClearDirectMessages(Contact!.Id); break;
            case ConversationKind.Channel: Core.Channels.ClearMessages(Channel!); break;
            case ConversationKind.Room: Core.Rooms.ClearHistory(Room!); break;
        }
        Messages.Clear();
        LoadMessages();
        Core.Notify(DataKind.Conversations);
    }

    [RelayCommand]
    private void ShowOnMap(string mapUri)
    {
        if (MeshCoreUrl.ParseMap(mapUri) is { } p)
        {
            _main.Navigate(Page.Map);
            _main.Map.CenterOn(p.Lat, p.Lon, 14, L.T("Shared location"));
        }
    }

    public async Task HandleLinkAsync(LinkDetector.Token token)
    {
        switch (token.Kind)
        {
            case LinkDetector.TokenKind.Url:
                AppHost.Dialogs.OpenUrl(token.Target!);
                break;
            case LinkDetector.TokenKind.Coordinate:
                ShowOnMap(token.Target!);
                break;
            case LinkDetector.TokenKind.Hashtag:
                if (await AppHost.Dialogs.Confirm(L.F("Join {0}?", token.Target!.ToLowerInvariant()), L.T("Join this public hashtag channel on your radio?"), L.T("Join")))
                    await Guard(async () =>
                    {
                        var ch = await Core.Channels.JoinHashtagAsync(token.Target!);
                        _main.Chats.OpenByKeyForce(MessageService.ChannelKey(ch.Idx));
                    }, L.T("Join channel"));
                break;
            case LinkDetector.TokenKind.Mention:
                var c = Core.Contacts.GetAll().FirstOrDefault(x => x.Name == token.Target);
                if (c is not null) { _main.Navigate(Page.Contacts); _main.Contacts.Select(c.Id); }
                break;
            case LinkDetector.TokenKind.MeshCoreLink:
                await DeepLinks.HandleAsync(token.Target!, _main);
                break;
            case LinkDetector.TokenKind.Contact:
                if (ContactShareUtilities.Parse(token.Target!) is not { } shared) break;
                var existing = Core.Contacts.GetAll().FirstOrDefault(x => x.PublicKey.AsSpan().SequenceEqual(shared.PublicKey));
                if (existing is not null) { _main.Navigate(Page.Contacts); _main.Contacts.Select(existing.Id); break; }
                if (Core.SelfInfo?.PublicKey is { } mine && mine.AsSpan().SequenceEqual(shared.PublicKey))
                {
                    await AppHost.Dialogs.ShowError(L.T("That's you"), L.T("This is your own radio's contact card."));
                    break;
                }
                if (!await AppHost.Dialogs.Confirm(L.F("Add {0}?", shared.Name), Formatters.AddContactPrompt(shared.Type, shared.PublicKey), L.T("Add"))) break;
                await Guard(async () =>
                {
                    var rec = await Core.Contacts.AddAsync(shared.PublicKey, shared.Name, shared.Type);
                    _main.Navigate(Page.Contacts);
                    _main.Contacts.Select(rec.Id);
                }, L.T("Add contact"));
                break;
        }
    }
}

public sealed record ReactionRequest(MessageItemViewModel Message, string Emoji);
