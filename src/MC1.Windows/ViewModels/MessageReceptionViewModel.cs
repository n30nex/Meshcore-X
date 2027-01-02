using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class ReceptionHop(string radioId, BeaconHop hop) : ViewModelBase
{
    public string Label { get; } = $"{hop.Label} [{hop.Hash}]";
    public string Name { get; } = hop.Confidence switch
    {
        "high" => hop.Label,
        "local" => hop.Label.Replace("Possible · ", "") + "?",
        _ => $"{hop.Hash}?"
    };
    public bool CanOpen { get; } = hop.PublicKey is { Length: 64 } && hop.Confidence is "high" or "local";
    public string Hint { get; } = hop.Confidence == "local"
        ? L.T("Possible local match. Open the candidate profile.")
        : L.T("Open repeater profile");
    public PropagationPoint Point { get; } = hop.Confidence != "high" || hop.PublicKey is not { Length: 64 }
        ? new(hop.Label, null, null) { Hash = hop.Hash }
        : new(hop.Label, hop.Latitude, hop.Longitude) { Hash = hop.Hash };
    internal string? VerifiedKey { get; } = hop.Confidence == "high" && hop.PublicKey is { Length: 64 } key
        ? key.ToUpperInvariant() : null;

    [RelayCommand]
    private Task Open() => Guard(async () =>
    {
        if (!CanOpen || Core.Messages.ScreenLocked || Core.RadioId != radioId) return;
        // An external repeater can be inspected without adding it to the radio or database.
        await ContactProfile.OpenHopAsync(radioId, hop);
    }, L.T("Could not open repeater"));
}

public sealed partial class ReceptionRow(string receiver, string? observerId, DateTimeOffset at, string signal,
    IReadOnlyList<ReceptionHop> hops, string delay) : ObservableObject
{
    public string Receiver { get; } = receiver;
    public string? ObserverId { get; } = observerId;
    public string Station { get; init; } = receiver;
    public DateTimeOffset At { get; } = at;
    public string Signal { get; } = signal.Length == 0 ? "" : (hops.Count == 0 ? L.T("Direct") : L.T("Last hop")) + " · " + signal;
    public IReadOnlyList<ReceptionHop> Hops { get; } = hops;
    public string Delay { get; } = delay;
    public double? Rssi { get; init; }
    public double? Snr { get; init; }
    public string SignalTag { get; internal set; } = "";
    public bool HasTag => SignalTag.Length > 0;
    public bool Uncertain { get; } = hops.Any(h => h.VerifiedKey == null);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ArrivalLabel))] private bool _highlighted;
    public string Time => At.LocalDateTime.ToString("HH:mm:ss");
    public string Clock => At.LocalDateTime.ToString("HH:mm:ss.fff");
    public string HopCount => Hops.Count switch { 0 => L.T("Direct"), 1 => L.T("1 hop"), _ => L.F("{0} hops", Hops.Count) };
    public bool HasHops => Hops.Count != 0;
    public bool Local => ObserverId is null;
    public string Route { get; } = hops.Count == 0 ? L.T("Direct") : string.Join(" → ", hops.Select(h => h.Name));
    public string TimeHint => At.LocalDateTime.ToString("ddd, MMM d · HH:mm:ss.fff");
    // Expose every visible field, including the time offset and disclosure state,
    // in one navigation stop. The expanded route and signal details are siblings.
    public string ArrivalLabel => $"{Receiver}, {Clock} {Delay}, {Route}, " +
        (Highlighted ? (HasHops ? HopCount + ", " + L.T("expanded") : L.T("expanded")) : L.T("collapsed"));

    // Rank final-hop levels only within one receiver. RSSI measures strength,
    // SNR describes clarity. No badge for a tie, missing data or a sole sample.
    internal static void RankSignals(IEnumerable<ReceptionRow> arrivals)
    {
        foreach (var group in arrivals.GroupBy(r => r.ObserverId))
        {
            var rows = group.ToList();
            if (rows.Count < 2) continue;
            foreach (var row in rows) row.SignalTag = "";
            if (rows.All(r => r.Rssi is double d && double.IsFinite(d)))
                Tag(r => r.Rssi!.Value, L.T("Strongest"));
            else if (rows.All(r => r.Snr is double d && double.IsFinite(d)))
                Tag(r => r.Snr!.Value, L.T("Clearest"));

            void Tag(Func<ReceptionRow, double> level, string tag)
            {
                var best = rows.Max(level);
                if (rows.Count(r => level(r) == best) == 1)
                    rows.First(r => level(r) == best).SignalTag = tag;
            }
        }
    }
}

// Group only identical recorded paths. Never infer equality from display names,
// or merge ambiguous prefixes into a chain of confirmed station identities.
public sealed record ReceptionPath(string Key, string Label, IReadOnlyList<ReceptionRow> Arrivals)
{
    public int Stations { get; } = Arrivals.Select(r => r.ObserverId).Distinct(StringComparer.OrdinalIgnoreCase).Count();
    public bool HeardLocally { get; } = Arrivals.Any(r => r.Local);
    public string Receivers { get; } = Describe(Arrivals);
    private string _prefix = "";
    private string _compact = Label;
    public string CardLabel => _prefix + _compact;
    public string Summary => $"{_prefix}{Label} · {Receivers}";
    public string Details => _prefix + Label + " · " + L.Plural(Stations, "{0} receiver", "{0} receivers");

    private static string Describe(IReadOnlyList<ReceptionRow> arrivals)
    {
        var names = arrivals.GroupBy(r => r.ObserverId, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.First().Local)
            .Select(g =>
            {
                string station = g.First().Local ? L.T("Local") : g.First().Station;
                return g.Count() == 1 ? station : $"{station} ×{g.Count()}";
            }).ToArray();
        return string.Join(" · ", names.Take(2)) + (names.Length > 2 ? $" +{names.Length - 2}" : "");
    }

    // Count distinct recorded paths, not the number of stations that submitted
    // copies of a packet. Repeated visits on a path contribute just once.
    internal static IReadOnlyDictionary<string, int> SharedRelays(IEnumerable<ReceptionPath> paths) =>
        paths.SelectMany(path => path.Arrivals[0].Hops.Select(h => h.VerifiedKey)
                .OfType<string>().Distinct(StringComparer.Ordinal))
            .GroupBy(key => key, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    internal static ReceptionPath[] Group(IEnumerable<ReceptionRow> rows)
    {
        static string Signature(ReceptionRow row) =>
            string.Join("/", row.Hops.Select(h => h.VerifiedKey ?? "?" + h.Point.Hash?.ToUpperInvariant()));
        var paths = rows.GroupBy(Signature, StringComparer.Ordinal)
            .Select(g => new ReceptionPath(g.Key, g.First().Route, g.ToArray()))
            .OrderByDescending(g => g.HeardLocally).ThenByDescending(g => g.Stations)
            .ThenBy(g => g.Arrivals[0].At).ThenBy(g => g.Arrivals[0].Hops.Count)
            .ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
        NameCards(paths);
        return paths;
    }

    // A shared prefix can fill both lines of a card. Lead with the hop count
    // and the most distinctive relay. Full labels remain on the tooltip, the
    // accessible name and the opened path. Display names never group arrivals.
    private static void NameCards(ReceptionPath[] paths)
    {
        const int compactAfter = 30;
        const int visiblePrefix = 24;
        foreach (var peers in paths.Where(p => p.Label.Length > compactAfter && p.Arrivals[0].Hops.Count > 1)
                     .GroupBy(p => (Count: p.Arrivals[0].Hops.Count, Last: p.Arrivals[0].Hops[^1].Name)))
        {
            int count = peers.Key.Count;
            if (peers.Count() == 1)
            {
                peers.First()._compact = L.F("{0} hops", count) + $" · … → {peers.Key.Last}";
                continue;
            }
            var uses = new Dictionary<(int Index, string Name), int>();
            foreach (var path in peers)
                for (int i = 0; i < count - 1; i++)
                {
                    var key = (i, path.Arrivals[0].Hops[i].Name);
                    uses[key] = uses.GetValueOrDefault(key) + 1;
                }
            foreach (var path in peers)
            {
                var hops = path.Arrivals[0].Hops;
                // Prefer the final relay on ties, but show the branch when paths rejoin.
                int branch = count - 1;
                int best = peers.Count();
                for (int i = branch - 1; i >= 0 && best > 1; i--)
                {
                    int frequency = uses[(i, hops[i].Name)];
                    if (frequency >= best) continue;
                    best = frequency;
                    branch = i;
                }
                var start = branch == 0 ? "" : "… → ";
                var end = branch == count - 1 ? "" :
                    (branch == count - 2 ? " → " : " → … → ") + hops[^1].Name;
                path._compact = L.F("{0} hops", count) + $" · {start}{hops[branch].Name}{end}";
            }
        }

        // Distinct relay identities can share the same display name, or even
        // the same first two lines. Put the discriminator before any clipping.
        foreach (var collision in Enumerable.Range(0, paths.Length).GroupBy(i =>
                     paths[i]._compact[..Math.Min(visiblePrefix, paths[i]._compact.Length)],
                     StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (int i in collision)
                paths[i]._prefix = L.F("Path {0} · ", i + 1);
    }
}

public sealed partial class MessageReceptionViewModel : ViewModelBase
{
    private readonly BeaconService _service;
    private readonly BeaconChatLocal _local;
    private BeaconChannelSummary? _summary;
    private readonly string _radio;
    private readonly bool _outgoing;
    private LocalRelay[]? _repeaters;
    private IReadOnlyDictionary<string, BeaconObserverLocation> _locations = new Dictionary<string, BeaconObserverLocation>();

    public MessageReceptionViewModel(MessageItemViewModel item, BeaconChatLocal local, BeaconChannelSummary? summary, BeaconService service,
        LocalRelay[]? relays = null, bool deferLocal = false)
    {
        _repeaters = relays;
        _local = local;
        _summary = summary;
        _service = service;
        _indexNotice = service.Region.Length == 0 ? L.T("Choose a Beacon region") : summary == null ? L.T("Checking Beacon…") : "";
        _radio = item.Record!.RadioId;
        Conversation = item.Conversation;
        _outgoing = item.IsOutgoing;
        Origin = item.IsOutgoing ? L.T("Me") : item.SenderDisplay;
        var channelName = item.Conversation.Channel?.DisplayName ?? L.T("Channel");
        var scope = service.Region.Length > 0 ? $"{channelName} · {service.Region}" : channelName;
        Caption = $"{scope}   ·   {item.Time.LocalDateTime:MMM d, HH:mm:ss}";
        Body = item.Body;
        // A validated cached packet is merged synchronously in LoadAsync.
        // Do not sort, group and notify for a local-only report nobody sees.
        if (!deferLocal) Present([]);
    }

    public string Origin { get; }
    public ConversationViewModel Conversation { get; }
    public string Caption { get; }
    public string Body { get; }
    public string PacketHash => _local.PacketHash;
    public string BeaconTitle => _service.Region.Length == 0 ? "Beacon" : $"Beacon · {_service.Region}";
    public int LocalCount => _local.Receptions.Count;
    public string LocalLabel => LocalCount == 0 ? L.T("No local receptions") : _outgoing
        ? (LocalCount == 1 ? L.T("1 echo") : L.F("{0} echoes", LocalCount))
        : (LocalCount == 1 ? L.T("Heard once") : LocalCount == 2 ? L.T("1 repeat") : L.F("{0} repeats", LocalCount - 1));
    [ObservableProperty] private int _beaconCount;
    [ObservableProperty] private string _receptionSummary = "";
    [ObservableProperty] private bool _busy;
    // An absent summary may still be pending. Update this text without rebuilding
    // the local map or clearing the selected route when the regional index arrives.
    private string _indexNotice;
    [ObservableProperty] private string _beaconChecked = "";

    private DateTimeOffset _lastCheck;
    internal void ShowIndexTime(DateTimeOffset checkedAt)
    {
        if (_service.Region.Length == 0 || checkedAt <= _lastCheck) return;
        _lastCheck = checkedAt;
        var when = checkedAt.ToLocalTime();
        BeaconChecked = L.F("Beacon · checked {0}", when.Date == DateTime.Today
            ? when.ToString("t") : when.ToString("g"));
    }
    private string _details = "";
    public string Status
    {
        get => _details.Length == 0 ? _indexNotice : _details;
        private set => SetProperty(ref _details, value);
    }
    internal void UpdateIndexNotice(string message)
    {
        SetProperty(ref _indexNotice, message, nameof(Status));
    }
    [ObservableProperty] private string _total = "";
    internal const int PathPreviewCount = 3;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TimelineTitle))]
    private IReadOnlyList<ReceptionRow> _timeline = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteChoices))]
    private bool _timelineExpanded;
    [ObservableProperty] private bool _radioDetails;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowUncertainty))]
    private IReadOnlyList<ReceptionRow> _displayRows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SharedLabel))] private ReceptionRow? _selected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRoutes)), NotifyPropertyChangedFor(nameof(PathsTitle)),
        NotifyPropertyChangedFor(nameof(RouteChoices)), NotifyPropertyChangedFor(nameof(MoreLabel)),
        NotifyPropertyChangedFor(nameof(HasMorePaths))]
    private IReadOnlyList<ReceptionPath> _paths = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SharedLabel)), NotifyPropertyChangedFor(nameof(FocusedLabel)), NotifyPropertyChangedFor(nameof(HasFocusedPath))]
    private ReceptionPath? _focusedPath;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteChoices)), NotifyPropertyChangedFor(nameof(MoreLabel))]
    private bool _allPaths;

    internal IReadOnlyDictionary<string, int> SharedRelayCounts { get; private set; } = new Dictionary<string, int>();
    public string SharedLabel
    {
        get
        {
            if (SharedRelayCounts.Count == 0) return "";
            var shared = Selected?.Hops ?? FocusedPath?.Arrivals[0].Hops;
            var candidates = shared ?? Paths.SelectMany(p => p.Arrivals[0].Hops);
            var relay = candidates.Where(h => h.VerifiedKey != null && SharedRelayCounts.ContainsKey(h.VerifiedKey))
                .MaxBy(h => SharedRelayCounts[h.VerifiedKey!]);
            return relay == null ? "" : L.F("{0} · on {1} of {2} paths", relay.Name, SharedRelayCounts[relay.VerifiedKey!], Paths.Count);
        }
    }
    public bool HasRoutes => Paths.Count != 0;
    public string PathsTitle => L.Plural(Paths.Count, "{0} path", "{0} paths");
    public string TimelineTitle => L.F("Timeline · {0}", Timeline.Count);
    public bool HasMorePaths => Paths.Count > PathPreviewCount;
    public string MoreLabel => AllPaths ? L.T("Show fewer paths") : L.F("Show all {0} paths", Paths.Count);
    public IReadOnlyList<ReceptionPath> RouteChoices => TimelineExpanded ? [] :
        AllPaths || !HasMorePaths ? Paths : Paths.Take(PathPreviewCount).ToArray();
    public bool HasFocusedPath => FocusedPath != null;
    public string FocusedLabel => FocusedPath?.Details ?? "";
    public bool HasBeacon => BeaconCount > 0;
    internal bool MissingPacket => !Busy && _summary != null && !HasBeacon;
    internal bool HistoryChecked { get; private set; }
    public bool ShowUncertainty => DisplayRows.Any(r => r.Uncertain);

    partial void OnSelectedChanged(ReceptionRow? oldValue, ReceptionRow? newValue)
    {
        if (oldValue != null) oldValue.Highlighted = false;
        if (newValue != null) newValue.Highlighted = true;
    }

    [RelayCommand]
    private void PickRoute(ReceptionPath? path)
    {
        if (path == null || !Paths.Any(p => ReferenceEquals(p, path))) return;
        Selected = null;
        FocusedPath = path;
        DisplayRows = path.Arrivals;
        TimelineExpanded = true;
        if (DisplayRows.Count == 1) Selected = DisplayRows[0];
    }

    [RelayCommand] private void TogglePaths() => AllPaths = !AllPaths;

    [RelayCommand] private void ShowPaths()
    {
        TimelineExpanded = false;
        ShowAll();
    }

    [RelayCommand] private void ShowTimeline()
    {
        ShowAll();
        TimelineExpanded = true;
    }

    [RelayCommand] private void ShowAll()
    {
        _pendingFocus = null;
        FocusedPath = null;
        Selected = null;
        DisplayRows = Timeline;
    }

    [RelayCommand] private void FocusArrival(ReceptionRow? row)
    {
        // A stale button may belong to an earlier filter or packet refresh.
        if (row == null || !DisplayRows.Contains(row)) return;
        TimelineExpanded = true;
        Selected = ReferenceEquals(Selected, row) ? null : row;
    }

    internal void FocusLocation((double Lat, double Lon) location)
    {
        var routes = RoutesFor(DisplayRows);
        var candidates = new List<ReceptionRow>();
        for (var i = 0; i < routes.Count; i++)
        {
            var receiver = routes[i].Points[^1];
            if (receiver.Located && receiver.Location == location) candidates.Add(DisplayRows[i]);
        }
        if (candidates.Count > 0)
        {
            int next = Selected == null ? 0 : candidates.IndexOf(Selected) + 1;
            TimelineExpanded = true;
            Selected = next == candidates.Count ? null : candidates[next];
            return;
        }
        var hops = DisplayRows.SelectMany(r => r.Hops)
            .Where(h => h.Point.Located && h.Point.Location == location && h.VerifiedKey != null)
            .DistinctBy(h => h.VerifiedKey).Take(2).ToList();
        if (hops.Count == 1) hops[0].OpenCommand.Execute(null);
    }

    internal bool HasNewSummary(BeaconChatFeed feed) =>
        feed.FindSummary(_local) is { } latest && latest != _summary;

    internal bool Matches(BeaconChatLocal packet, BeaconChannelSummary? summary) =>
        _summary == summary && _local.PacketHash == packet.PacketHash && _local.ChannelHash == packet.ChannelHash &&
        _local.Receptions.Count == packet.Receptions.Count && _local.Receptions.Zip(packet.Receptions).All(pair =>
            pair.First.ReceivedAt == pair.Second.ReceivedAt && pair.First.Snr == pair.Second.Snr &&
            pair.First.Rssi == pair.Second.Rssi && pair.First.Hops.SequenceEqual(pair.Second.Hops));

    internal double ScrollOffset { get; set; }

    // Times and recorded prefixes survive resolution of a possible relay to a
    // verified one. Labels, observer display names and list positions can change.
    private static bool SameArrival(ReceptionRow row, ReceptionRow previous) =>
        row.ObserverId == previous.ObserverId && row.At == previous.At &&
        row.Hops.Select(h => h.Point.Hash).SequenceEqual(
            previous.Hops.Select(h => h.Point.Hash), StringComparer.OrdinalIgnoreCase);

    // Keep identifiers only. A saved selection must bind to the freshly loaded
    // route and receiver, never a former report or an index in a reordered list.
    internal sealed record PacketFocus(string Radio, string Region, byte Channel, string Hash,
        string? Path, string? Observer, DateTimeOffset? At, string? Hops);
    private PacketFocus? _pendingFocus;

    private static string RecordedHops(ReceptionRow row) =>
        string.Join("/", row.Hops.Select(h => h.Point.Hash));

    internal PacketFocus? CaptureFocus() => _pendingFocus ??
        (FocusedPath == null && Selected == null ? null :
            new PacketFocus(_radio, _service.Region, _local.ChannelHash, PacketHash, FocusedPath?.Key,
                Selected?.ObserverId, Selected?.At, Selected == null ? null : RecordedHops(Selected)));

    // Local arrivals can be ready before the Beacon index. Retry once the
    // matching report arrives, unless the user has already chosen another view.
    partial void OnTimelineExpandedChanged(bool value) => _pendingFocus = null;
    partial void OnAllPathsChanged(bool value) => _pendingFocus = null;

    internal void ResumeFocus(PacketFocus focus)
    {
        if (_radio != focus.Radio || _service.Region != focus.Region ||
            _local.ChannelHash != focus.Channel || PacketHash != focus.Hash) return;
        _pendingFocus = HasBeacon ? null : focus;
        var path = focus.Path == null ? null : Paths.FirstOrDefault(p => p.Key == focus.Path);
        if (focus.Path != null && path == null) return;
        var rows = path?.Arrivals ?? Timeline;
        var selected = focus.At == null ? null : rows.FirstOrDefault(r =>
            r.At == focus.At && r.ObserverId == focus.Observer &&
            string.Equals(RecordedHops(r), focus.Hops, StringComparison.OrdinalIgnoreCase));
        if (focus.At != null && selected == null) return;
        _pendingFocus = null;
        FocusedPath = path;
        DisplayRows = rows;
        Selected = selected;
        TimelineExpanded = true;
    }

    internal void RestoreState(MessageReceptionViewModel previous)
    {
        if (Conversation != previous.Conversation || _radio != previous._radio || _service.Region != previous._service.Region ||
            PacketHash != previous.PacketHash || _local.ChannelHash != previous._local.ChannelHash) return;

        RadioDetails = previous.RadioDetails;
        AllPaths = previous.AllPaths;
        TimelineExpanded = previous.TimelineExpanded;
        RestoreFocus(previous.FocusedPath, previous.Selected);
        if (previous._pendingFocus is { } focus) ResumeFocus(focus);
        ScrollOffset = previous.ScrollOffset;
    }

    // A local prefix may have gained an identity while Beacon was loading. Hold
    // focus on the same arrival even if its route key changed during resolution.
    private void RestoreFocus(ReceptionPath? path, ReceptionRow? selected)
    {
        FocusedPath = path == null ? null : Paths.FirstOrDefault(p => p.Key == path.Key)
            ?? Paths.FirstOrDefault(p => p.Arrivals.Any(r => SameArrival(r, selected ?? path.Arrivals[0])));
        DisplayRows = FocusedPath?.Arrivals ?? Timeline;
        Selected = selected == null ? null : DisplayRows.FirstOrDefault(r => SameArrival(r, selected));
    }

    public Task LoadAsync(CancellationToken ct) => LoadAsync(ct, null, null);

    internal async Task LoadAsync(CancellationToken ct, BeaconChatFeed? feed, BeaconPacket? restored,
        Action? timelineReady = null)
    {
        Busy = true;
        try
        {
            if (_repeaters == null && _local.Receptions.Any(r => r.Hops.Count > 0))
            {
                _repeaters = await Task.Run(() => Core.Db.GetReceptionRelays(_radio,
                    _local.Receptions.SelectMany(r => r.Hops)), ct);
                ct.ThrowIfCancellationRequested();
                if (_repeaters.Length > 0 && restored == null) Present([]);
            }
            ct.ThrowIfCancellationRequested();
            if (_service.Region.Length == 0) return;
            if (_summary is null && feed?.Service == _service && feed.Error == null &&
                feed.OutsideRecentIndex(_local, DateTimeOffset.UtcNow))
            {
                HistoryChecked = true;
                Status = L.T("Checking Beacon history…");
                (_summary, restored) = await feed.LookupHistoryAsync(_local, ct);
                ct.ThrowIfCancellationRequested();
                if (_summary == null)
                {
                    Status = L.F("No match in {0} history", _service.Region);
                    return;
                }
                UpdateIndexNotice("");
            }
            if (_summary is null || !_summary.PacketHash.Equals(_local.PacketHash, StringComparison.OrdinalIgnoreCase)) return;

            Status = L.T("Checking…");
            var packet = restored ?? await _service.GetChannelPacketAsync(_summary.PacketHash, _local.ChannelHash, ct);
            ct.ThrowIfCancellationRequested();
            if (restored == null) ShowIndexTime(DateTimeOffset.UtcNow);
            if (packet?.Receptions is not { Count: > 0 } receipts ||
                (_local.Queued is { } queued && !receipts.Any(r => queued.Near(r.HeardAt))))
            {
                Status = L.T("No Beacon paths reported");
                return;
            }
            Present(receipts);
            if (restored == null) feed?.RememberPacket(_summary, _local.ChannelHash, packet);
            Status = "";
            try
            {
                var locations = _service.GetObserverLocationsAsync(receipts.Select(r => r.Iata), ct);
                if (!locations.IsCompleted) timelineReady?.Invoke();
                _locations = await locations;
            }
            catch (BeaconException) { Status = L.T("Locations unavailable"); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (BeaconException) { Status = L.T("Beacon unavailable"); }
        catch (Exception) { Status = L.T("Some details unavailable"); }
        finally
        {
            // Rendering uses resolved hops. Do not retain all contacts and
            // discovery records for the lifetime of an open inspector.
            _repeaters = null;
            Busy = false;
        }
    }

    private void Present(IReadOnlyList<BeaconReception> receipts)
    {
        var first = _local.Receptions.Select(r => r.ReceivedAt).Concat(receipts.Select(r => r.HeardAt)).DefaultIfEmpty().Min();
        var relays = receipts.SelectMany(r => r.Hops).ToLookup(h => h.Hash, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, BeaconHop>(StringComparer.OrdinalIgnoreCase);
        BeaconHop LocalHop(string hash)
        {
            if (!resolved.TryGetValue(hash, out var hop))
                resolved[hash] = hop = ResolveLocal(hash, relays[hash], _repeaters ?? []);
            return hop;
        }
        var rows = new List<ReceptionRow>();
        int localIndex = 0;
        foreach (var r in _local.Receptions.OrderBy(r => r.ReceivedAt))
        {
            var label = _outgoing ? L.F("Local · echo {0}", localIndex + 1) :
                localIndex == 0 ? L.T("Local") : L.F("Local · repeat {0}", localIndex);
            Add(label, null, r.ReceivedAt, r.Snr, r.Rssi, r.Hops.Select(LocalHop), L.T("Local"));
            localIndex++;
        }
        foreach (var r in receipts)
            Add(string.IsNullOrEmpty(r.Iata) ? r.ObserverName : $"{r.ObserverName} · {r.Iata}",
                r.ObserverId, r.HeardAt, r.Snr, r.Rssi, r.Hops, r.ObserverName);

        ReceptionRow.RankSignals(rows);
        Timeline = rows.OrderBy(r => r.At).ToArray();
        var receivers = BeaconCount = Timeline.Where(r => !r.Local)
            .DistinctBy(r => r.ObserverId, StringComparer.OrdinalIgnoreCase).Count();
        OnPropertyChanged(nameof(HasBeacon));
        Paths = ReceptionPath.Group(Timeline);
        SharedRelayCounts = ReceptionPath.SharedRelays(Paths);
        OnPropertyChanged(nameof(SharedLabel));
        RestoreFocus(FocusedPath, Selected);
        if (_pendingFocus is { } focus) ResumeFocus(focus);
        var local = _local.Queued != null ? L.T("Beacon only · No local recording") :
            LocalCount == 0 ? "" : _outgoing
                ? L.Plural(LocalCount, "{0} local echo", "{0} local echoes")
                : LocalCount switch
                {
                    1 => L.T("Heard once here"),
                    2 => L.T("Heard twice here"),
                    _ => L.F("Heard {0} times here", LocalCount)
                };
        ReceptionSummary = rows.Count == 0 && local.Length == 0 ? L.T("No receptions") :
            string.Join(" · ", new[] { local,
                HasBeacon ? L.F("{0} on Beacon ({1})", receivers, _service.Region) : "",
                HasRoutes ? PathsTitle : "" }.Where(label => label.Length != 0));
        Total = L.Plural(LocalCount, "{0} local reception", "{0} local receptions") +
            (receivers == 0 ? "" : "    ·    " + L.Plural(receivers, "{0} Beacon receiver", "{0} Beacon receivers") +
                "    ·    " + L.Plural(rows.Count, "{0} arrival", "{0} arrivals"));

        void Add(string receiver, string? id, DateTimeOffset time, double? snr, double? rssi, IEnumerable<BeaconHop> hops, string station)
        {
            var signal = string.Join("   ", new[] { snr is null ? "" : $"SNR {snr:0.##} dB",
                rssi is null ? "" : $"RSSI {rssi:0} dBm" }.Where(s => s.Length != 0));
            var delta = time - first;
            var delay = delta == TimeSpan.Zero ? L.T("First") : delta.TotalSeconds < 1 ?
                $"+{delta.TotalMilliseconds:0} ms" : $"+{delta.TotalSeconds:0.###} s";
            rows.Add(new(receiver, id, time, signal, hops.Select(h => new ReceptionHop(_radio, h)).ToArray(), delay)
                { Rssi = rssi, Snr = snr, Station = station });
        }
    }

    internal static BeaconHop ResolveLocal(string hash, IEnumerable<BeaconHop> remote, IEnumerable<LocalRelay> repeaters)
    {
        var known = repeaters.Where(c => c.Key.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (known is [{ Blocked: true }]) return new(hash, L.T("Unavailable"), "none");
        var matches = remote.Where(h => h.Confidence == "high" && h.PublicKey is not null)
            .DistinctBy(h => h.PublicKey).Take(2).ToArray();
        if (known.Length > 1 || matches.Length > 1 || remote.Any(h => h.Confidence == "ambiguous") ||
            (known.Length == 1 && matches.Length == 1 &&
             !known[0].Key.Equals(matches[0].PublicKey, StringComparison.OrdinalIgnoreCase)))
            return new(hash, L.T("Ambiguous"), "ambiguous");
        if (matches.Length == 1) return matches[0];
        // A prefix alone isn't proof of location. Keep it out of the map.
        if (known is [var candidate]) return new(hash, $"Possible · {candidate.Name}", "local",
            candidate.Key, candidate.Latitude, candidate.Longitude);
        return new(hash, L.T("Unknown"), "none");
    }

    public IReadOnlyList<PropagationRoute> BuildRoutes() => RoutesFor(Timeline);

    private IReadOnlyList<PropagationRoute> RoutesFor(IReadOnlyList<ReceptionRow> rows)
    {
        var self = _radio == Core.RadioId ? Core.SelfInfo : null;
        // Channel text carries a display name without a verified sender identity or GPS fix.
        var origin = new PropagationPoint(Origin, _outgoing ? self?.Latitude : null, _outgoing ? self?.Longitude : null);
        return rows.Select(row =>
        {
            var location = row.ObserverId is null ? null : _locations.GetValueOrDefault(row.ObserverId);
            var end = new PropagationPoint(row.Receiver, row.Local ? self?.Latitude : location?.Latitude,
                row.Local ? self?.Longitude : location?.Longitude);
            return new PropagationRoute(row.Receiver, row.At, [origin, .. row.Hops.Select(h => h.Point with { Profile = h.CanOpen ? h : null }), end]);
        }).ToArray();
    }

    // Keep map, replay, sharing and inspection scoped to exactly the same
    // observations. Selecting one row must not include the other receivers.
    internal IReadOnlyList<ReceptionRow> VisibleArrivals => Selected is { } row ? [row] : DisplayRows;
    internal IReadOnlyList<PropagationRoute> VisibleRoutes() => RoutesFor(VisibleArrivals);

    [RelayCommand]
    private Task Repeaters() => Guard(() => Services.MapLabTools.InspectAsync(VisibleRoutes()));

    [RelayCommand]
    private Task InspectArrival(ReceptionRow? selected) => Guard(async () =>
    {
        if (selected != null && DisplayRows.Contains(selected))
            await Services.MapLabTools.InspectAsync(RoutesFor([selected]));
    });

    internal PropagationViewModel CreateReplay() => new($"{Origin}   ·   {Caption}", VisibleRoutes());
}
