using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using MC1.Core.Models;
using MC1.Core.Utilities;
using MC1.Windows.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record ReactionChip(string Emoji, int Count)
{
    public string Text => Count > 1 ? $"{Emoji} {Count}" : Emoji;
}

public sealed record ReceptionBadge(string Label, string Hint, bool Matched = false, bool LocalOnly = false, int? Count = null)
{
    public static readonly ReceptionBadge Checking = new(L.T("Checking…"), L.T("Looking for this packet in the local RX log."));
    internal static readonly ReceptionBadge SendFailed = new(L.T("Send failed"), L.T("No return path available."));
    internal static readonly ReceptionBadge Pending = new(L.T("Pending"), L.T("Waiting for the radio."));
    internal static readonly ReceptionBadge RecordingOff = new(L.T("Recording off"), L.T("Turn on RX logging in Settings to save future paths."));
    internal static readonly ReceptionBadge NoEcho = new(L.T("No echo"), L.T("Your radio hasn’t recorded a matching repeat."));
    internal static readonly ReceptionBadge NotRecorded = new(L.T("No recording"), L.T("No matching packet in your radio log."));
    public string AccessibleName => L.F("{0}. {1} Open reception details.", Label, Hint);
}

public sealed partial class MessageItemViewModel : ObservableObject
{
    // Older XCAN builds and other clients can still send a quoted line.
    private static readonly Regex ReplyRegex = new(@"^@\[([^\]\r\n]+)\]\r?\n>([^\r\n]*)\r?\n", RegexOptions.Compiled);

    public required string Id { get; init; }
    public required ConversationViewModel Conversation { get; init; }
    public MessageRecord? Record { get; private set; }
    public RoomMessageRecord? RoomRecord { get; private set; }

    public string Text { get; private init; } = "";
    // A chat can load thousands of records to restore a reading position. Only
    // parse the rows actually bound to a bubble, inspector or reply. From()
    // replaces the entire item if its wire text changes.
    private ParsedBody? _parsed;
    private ParsedBody Parsed => _parsed ??= new(Text);
    internal bool HasParsedBody => _parsed != null;
    public string Body => Parsed.Body;
    public string? QuoteName => Parsed.QuoteName;
    public string? QuoteText => Parsed.QuoteText;
    public MessageItemViewModel? QuoteContent => HasQuote ? this : null;
    public MessageItemViewModel? OutgoingContent => IsOutgoing ? this : null;
    public bool HasQuote => QuoteName is not null;
    public bool IsOutgoing { get; private set; }
    public string? SenderName { get; private set; }
    public string SenderDisplay { get; private set; } = "";
    public string SenderColor { get; private set; } = "#2463EB";
    public string SenderKey { get; private set; } = "";
    public bool CanShowSender { get; private set; }
    public DateTimeOffset Time { get; private set; }
    /// <summary>When this PC received the message (backlog from the radio can arrive long after it was sent).</summary>
    public long ReceivedAt => Record?.CreatedAt ?? RoomRecord?.CreatedAt ?? 0;
    private string? _timeText;
    public string TimeText => _timeText ??= Formatters.Ago(Time);
    public string ExactTime => Time.ToLocalTime().ToString("dddd, MMM d, yyyy · HH:mm:ss zzz", L.DateCulture);
    internal void RefreshTime()
    {
        if (_timeText != null && DateTimeOffset.UtcNow - Time < TimeSpan.FromDays(31))
            SetProperty(ref _timeText, Formatters.Ago(Time), nameof(TimeText));
    }
    public bool IsMention { get; private set; }
    public string? MapUri => Parsed.MapUri;
    public string? FirstUrl => Parsed.FirstUrl;
    public bool IsImageUrl => FirstUrl is { } url && LinkDetector.IsImageUrl(url);
    /// <summary>"MECP: &lt;wire text&gt;" when the message is an MECP emergency message (shown under its reading).</summary>
    public string? MecpDetail => Parsed.MecpDetail;
    public bool IsMecp => MecpDetail is not null;

    [ObservableProperty] private string? _dayHeader;
    [ObservableProperty] private bool _showSender;
    /// <summary>Shows the "New messages" line above this message (the first one not yet seen).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(DividerContent))]
    private bool _showNewDivider;
    public MessageItemViewModel? DividerContent => ShowNewDivider ? this : null;
    [ObservableProperty] private string _statusIcon = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDelivery))] private bool _isFailed;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDelivery))] private bool _isPending;
    [ObservableProperty] private bool _isDelivered;
    [ObservableProperty] private string? _metaText;
    /// <summary>Your channel message was repeated this many times (chip with the "repeat" arrows, like iOS).</summary>
    [ObservableProperty] private int _repeatCount;
    /// <summary>Hops a received flood message took (chip with the arrow hopping off the ground, like iOS).</summary>
    [ObservableProperty] private int? _hopCount;
    /// <summary>How many times a received channel message was heard (chip with the ear, like iOS).</summary>
    [ObservableProperty] private int _heardCount;
    [ObservableProperty] private bool _isHighlighted;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowDelivery))] private bool _noRepeat;
    public bool ShowDelivery => IsOutgoing && (IsFailed || IsPending || NoRepeat || Conversation.AdvancedMode);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ReceiverLabel)), NotifyPropertyChangedFor(nameof(ShowReceptionBadge)),
     NotifyPropertyChangedFor(nameof(ReceptionContent))]
    private ReceptionBadge _receptionBadge = ReceptionBadge.Checking;
    public bool ShowReceptionBadge => Conversation.IsBeaconChannel && ReceiverLabel != null;
    public MessageItemViewModel? ReceptionContent => ShowReceptionBadge ? this : null;
    public string? ReceiverLabel => ReceptionBadge.Matched || ReceptionBadge.LocalOnly ? ReceptionBadge.Label : null;

    internal void SetMissingReception(bool logging)
    {
        ReceptionBadge = (logging, IsOutgoing, IsFailed, IsPending) switch
        {
            (_, true, true, _) => ReceptionBadge.SendFailed,
            (_, true, _, true) => ReceptionBadge.Pending,
            (false, _, _, _) => ReceptionBadge.RecordingOff,
            (_, true, _, _) => ReceptionBadge.NoEcho,
            _ => ReceptionBadge.NotRecorded
        };
    }
    [ObservableProperty] private string? _linkTitle;
    [ObservableProperty] private string? _linkHost;
    [ObservableProperty] private Bitmap? _linkImage;
    [ObservableProperty] private bool _hasLinkPreview;
    [ObservableProperty] private Bitmap? _inlineImage;

    private ObservableCollection<ReactionChip>? _reactions;
    public ObservableCollection<ReactionChip> Reactions => _reactions ??= new();
    public bool HasReactions => _reactions is { Count: > 0 };
    public ObservableCollection<ReactionChip>? VisibleReactions => HasReactions ? _reactions : null;
    public bool HasDayHeader => DayHeader is not null;
    public bool CanResend => IsOutgoing && (IsFailed || Record is { Status: (int)MessageStatus.Sent });
    public bool IsChannelIncoming => Record?.ChannelIndex is not null && !IsOutgoing;
    public bool HasMap => MapUri is not null && (AppHost.Core?.Settings.Current.ShowMapPreviews ?? true);
    // A null preview leaves the optional media template uninstantiated, including
    // the map's tile subscriptions, for ordinary messages.
    public MessageItemViewModel? PreviewContent => HasMap || FirstUrl != null ? this : null;
    private bool? _expanded;
    public bool DetailsExpanded => _expanded ?? Conversation.AdvancedMode;
    public MessageItemViewModel? AdvancedContent => DetailsExpanded ? this : null;
    public string DetailAction => DetailsExpanded ? L.T("Hide signal and hops") : L.T("Show signal and hops");
    public void ToggleDetails()
    {
        _expanded = !DetailsExpanded;
        NotifyDetails();
    }

    internal void RefreshAdvancedContent()
    {
        _expanded = null;
        NotifyDetails();
        if (IsOutgoing) OnPropertyChanged(nameof(ShowDelivery));
    }

    private void NotifyDetails()
    {
        OnPropertyChanged(nameof(AdvancedContent));
        OnPropertyChanged(nameof(DetailsExpanded));
        OnPropertyChanged(nameof(DetailAction));
    }
    public double MapLat => Parsed.MapLat;
    public double MapLon => Parsed.MapLon;
    public IReadOnlyList<MC1.Windows.Controls.MapMarker> MapMarkers => Parsed.MapMarkers;
    public bool HasStatus => StatusText.Length > 0;
    public bool HasRepeatChip => RepeatCount > 0;
    public string RepeatTip => L.Plural(RepeatCount, "Heard {0} repeat", "Heard {0} repeats");
    public bool HasHopChip => HopCount is not null;
    public string HopTip => HopCount switch { 0 => L.T("Received directly (0 hops)"), var n => L.Plural(n ?? 0, "{0} hop", "{0} hops") };
    public bool HasHeardChip => HeardCount > 0;
    public string HeardTip => L.Plural(HeardCount, "Heard once", "Heard {0} times");
    public bool HasChips => HasRepeatChip || HasHopChip || HasHeardChip;
    public bool HasMeta => MetaText is not null;

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void React(string emoji) => Conversation.ReactCommand.Execute(new ReactionRequest(this, emoji));
    public IReadOnlyList<LinkDetector.Token> Tokens => Parsed.Tokens;

    partial void OnDayHeaderChanged(string? value) => OnPropertyChanged(nameof(HasDayHeader));
    partial void OnStatusTextChanged(string value) => OnPropertyChanged(nameof(HasStatus));
    partial void OnRepeatCountChanged(int value) { OnPropertyChanged(nameof(HasRepeatChip)); OnPropertyChanged(nameof(RepeatTip)); OnPropertyChanged(nameof(HasChips)); }
    partial void OnHopCountChanged(int? value) { OnPropertyChanged(nameof(HasHopChip)); OnPropertyChanged(nameof(HopTip)); OnPropertyChanged(nameof(HasChips)); }
    partial void OnHeardCountChanged(int value) { OnPropertyChanged(nameof(HasHeardChip)); OnPropertyChanged(nameof(HeardTip)); OnPropertyChanged(nameof(HasChips)); }
    partial void OnMetaTextChanged(string? value) => OnPropertyChanged(nameof(HasMeta));

    public static MessageItemViewModel From(MessageRecord m, ConversationViewModel conv, MessageItemViewModel? shown = null)
    {
        var vm = shown?.Record is not null && shown.Text == m.Text
            ? shown : new MessageItemViewModel { Id = m.Id, Conversation = conv, Text = m.Text };
        vm.Apply(m);
        return vm;
    }

    public static MessageItemViewModel From(RoomMessageRecord m, ConversationViewModel conv, MessageItemViewModel? shown = null)
    {
        var vm = shown?.RoomRecord is not null && shown.Text == m.Text
            ? shown : new MessageItemViewModel { Id = m.Id, Conversation = conv, Text = m.Text };
        vm.Apply(m);
        return vm;
    }

    private sealed class ParsedBody
    {
        public string Body { get; }
        public string? QuoteName { get; }
        public string? QuoteText { get; }
        public string? MecpDetail { get; }
        public string? FirstUrl { get; }
        public string? MapUri { get; }
        public double MapLat { get; }
        public double MapLon { get; }
        public IReadOnlyList<MC1.Windows.Controls.MapMarker> MapMarkers { get; } = [];
        public IReadOnlyList<LinkDetector.Token> Tokens { get; }

        public ParsedBody(string text)
        {
            // MECP displays phrases in the app's language. Keep the wire text in the details.
            if (MC1.Core.Mecp.MecpCatalog.Reading(text) is { } reading)
            {
                MecpDetail = L.F("MECP: {0}", text);
                Body = reading;
            }
            else if (text.StartsWith("@[", StringComparison.Ordinal) && ReplyRegex.Match(text) is { Success: true } match)
            {
                QuoteName = match.Groups[1].Value;
                QuoteText = match.Groups[2].Value;
                Body = text[match.Length..];
            }
            else Body = text;
            Tokens = LinkDetector.Tokenize(Body);
            FirstUrl = Tokens.FirstOrDefault(t => t.Kind == LinkDetector.TokenKind.Url)?.Target;
            if (Tokens.FirstOrDefault(t => t.Kind == LinkDetector.TokenKind.Coordinate)?.Target is { } uri &&
                MeshCoreUrl.ParseMap(uri) is { } pos)
            {
                MapUri = uri;
                MapLat = pos.Lat;
                MapLon = pos.Lon;
                MapMarkers = [new MC1.Windows.Controls.MapMarker { Id = "pin", Latitude = pos.Lat, Longitude = pos.Lon, Label = "", Kind = MC1.Windows.Controls.MapMarkerKind.Pin }];
            }
        }
    }

    private void Apply(MessageRecord m)
    {
        var wasResendable = CanResend;
        var previous = Record;
        Record = m;
        IsOutgoing = m.IsOutgoing;
        var core = AppHost.Core;
        SenderName = m.SenderName;
        SenderDisplay = m.IsOutgoing ? core.SelfName : m.SenderName ?? Conversation.Contact?.DisplayName ?? "";
        SenderKey = m.IsOutgoing ? "self" : m.SenderName ?? m.ContactId ?? "";
        SenderColor = Formatters.ColorFor(SenderKey);
        CanShowSender = m.ChannelIndex is not null && !m.IsOutgoing;
        SetTime(m.Date);
        IsMention = m.ContainsSelfMention && !m.IsOutgoing;
        var status = m.MessageStatus;
        IsFailed = m.IsOutgoing && status == MessageStatus.Failed;
        IsPending = m.IsOutgoing && status is MessageStatus.Pending or MessageStatus.Sending or MessageStatus.Retrying;
        IsDelivered = m.IsOutgoing && status == MessageStatus.Delivered;
        var (icon, statusText) = !m.IsOutgoing ? ("", "") : status switch
        {
            MessageStatus.Pending => ("Icon.ClockOutline", L.T("Queued")),
            MessageStatus.Sending => ("Icon.ClockOutline", L.T("Sending…")),
            MessageStatus.Retrying => ("Icon.Refresh", L.F("Retrying {0}/{1}", m.RetryAttempt + 1, Math.Max(1, m.MaxRetryAttempts))),
            MessageStatus.Sent => ("Icon.Check", L.T("Sent")),
            MessageStatus.Delivered => ("Icon.CheckAll", m.RoundTripTime is { } rtt ? L.F("Delivered · {0:0.0}s", rtt / 1000.0) : L.T("Delivered")),
            MessageStatus.Failed => ("Icon.AlertCircleOutline", L.T("Not delivered")),
            _ => ("", ""),
        };
        RepeatCount = m.IsOutgoing && m.ChannelIndex is not null && core.Settings.Current.ShowHeardRepeats ? m.HeardRepeats : 0;
        StatusIcon = icon;
        StatusText = m.SendCount > 1 && m.IsOutgoing ? statusText + " · " + L.F("sent {0}×", m.SendCount) : statusText;
        int? hops = null;
        string? meta = null;
        if (!m.IsOutgoing)
        {
            // Database refreshes return new records. Reuse the formatted label
            // only when we can compare separate snapshots of both inputs.
            bool sameLabel = previous is { IsOutgoing: false } && !ReferenceEquals(previous, m) &&
                previous.Snr == m.Snr && previous.RegionScope == m.RegionScope;
            if (sameLabel) meta = MetaText;
            else if (m.Snr is { } snr) meta = $"SNR {snr:0.#}";
            // Like the iPhone app: flood-routed messages (all channel messages) show how many hops they took,
            // and channel messages heard more than once show how many times.
            var floodRouted = m.ChannelIndex is not null || m.PathLength != 0xFF;
            if (floodRouted && PathEncoding.Decode((byte)m.PathLength) is { } h) hops = h.HopCount;
            if (!sameLabel && m.RegionScope is { } region) meta = meta is null ? region : $"{meta} · {region}";
        }
        HopCount = hops;
        HeardCount = !m.IsOutgoing && m.HeardRepeats > 0 ? 1 + m.HeardRepeats : 0;
        MetaText = meta;
        if (_reactionSummary != m.ReactionSummary)
        {
            _reactionSummary = m.ReactionSummary;
            if (HasReactions) Reactions.Clear();
            foreach (var (emoji, count) in ReactionParser.ParseSummary(m.ReactionSummary)) Reactions.Add(new ReactionChip(emoji, count));
            OnPropertyChanged(nameof(HasReactions));
            OnPropertyChanged(nameof(VisibleReactions));
        }
        if (wasResendable != CanResend) OnPropertyChanged(nameof(CanResend));
    }

    private string? _reactionSummary;

    private void Apply(RoomMessageRecord m)
    {
        var wasResendable = CanResend;
        RoomRecord = m;
        IsOutgoing = m.IsFromSelf;
        SenderName = m.AuthorName;
        SenderDisplay = m.IsFromSelf ? AppHost.Core.SelfName : m.AuthorName;
        SenderKey = Convert.ToHexString(m.AuthorKeyPrefix);
        SenderColor = Formatters.ColorFor(SenderKey);
        CanShowSender = !m.IsFromSelf;
        SetTime(DateTimeOffset.FromUnixTimeSeconds(m.Timestamp));
        var status = m.MessageStatus;
        IsFailed = m.IsFromSelf && status == MessageStatus.Failed;
        IsPending = m.IsFromSelf && status is MessageStatus.Pending or MessageStatus.Sending;
        IsDelivered = m.IsFromSelf && status == MessageStatus.Delivered;
        (StatusIcon, StatusText) = !m.IsFromSelf ? ("", "") : status switch
        {
            MessageStatus.Pending => ("Icon.ClockOutline", L.T("Posting…")),
            MessageStatus.Sent => ("Icon.Check", L.T("Sent")),
            MessageStatus.Delivered => ("Icon.CheckAll", L.T("Posted")),
            MessageStatus.Failed => ("Icon.AlertCircleOutline", L.T("Not delivered")),
            _ => ("", ""),
        };
        if (wasResendable != CanResend) OnPropertyChanged(nameof(CanResend));
    }

    private void SetTime(DateTimeOffset value)
    {
        if (Time == value) return;
        Time = value;
        _timeText = null;
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(ExactTime));
    }

    private bool _previewRequested;
    internal void PrepareForDisplay()
    {
        RefreshTime();
        if (_previewRequested || Record is not { } record || FirstUrl == null) return;
        _previewRequested = true;
        _ = LoadPreviewAsync(record);
    }

    /// <summary>
    /// Loads the picture or link preview after the bubble is shown (the fetch and decoding run in the background, so
    /// a slow site never holds up the chat).
    /// </summary>
    private async Task LoadPreviewAsync(MessageRecord m)
    {
        var settings = AppHost.Core.Settings.Current;
        if (FirstUrl is null) return;
        try
        {
            if (IsImageUrl && settings.ShowInlineImages)
            {
                var image = await LinkPreviewService.Instance.LoadInlineImageAsync(LinkDetector.DirectImageUrl(FirstUrl), 360);
                InlineImage = image.Image;
                // An image link that is really a page (imgur, prnt.sc…) gets a link preview instead.
                if (!image.ServesPage) return;
            }
            if (!settings.ShowLinkPreviews) return;
            var preview = await LinkPreviewService.Instance.GetPreviewAsync(m, FirstUrl);
            if (preview is null) return;
            LinkTitle = preview.Title;
            LinkHost = preview.Host;
            LinkImage = preview.Image;
            HasLinkPreview = !string.IsNullOrEmpty(preview.Title) || preview.Image is not null;
        }
        catch { /* previews are best-effort */ }
    }
}
