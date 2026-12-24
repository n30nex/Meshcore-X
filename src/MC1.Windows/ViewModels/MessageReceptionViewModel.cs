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
        ? "Possible local match. Open the candidate profile."
        : "Open repeater profile";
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
    }, "Could not open repeater");
}

public sealed partial class ReceptionRow(string receiver, string? observerId, DateTimeOffset at, string signal,
    IReadOnlyList<ReceptionHop> hops, string delay) : ObservableObject
{
    public string Receiver { get; } = receiver;
    public string? ObserverId { get; } = observerId;
    public DateTimeOffset At { get; } = at;
    public string Signal { get; } = signal.Length == 0 ? "" : (hops.Count == 0 ? "Direct · " : "Last hop · ") + signal;
    public IReadOnlyList<ReceptionHop> Hops { get; } = hops;
    public string Delay { get; } = delay;
    public double? Rssi { get; init; }
    public double? Snr { get; init; }
    public string SignalTag { get; internal set; } = "";
    public bool HasTag => SignalTag.Length > 0;
    public bool Uncertain { get; } = hops.Any(h => h.VerifiedKey == null);
    [ObservableProperty] private bool _highlighted;
    public string Time => At.LocalDateTime.ToString("HH:mm:ss");
    public string Clock => At.LocalDateTime.ToString("HH:mm:ss.fff");
    public string HopCount => Hops.Count switch { 0 => "Direct", 1 => "1 hop", _ => $"{Hops.Count} hops" };
    public bool HasHops => Hops.Count != 0;
    public bool Local => ObserverId is null;
    public string Route { get; } = hops.Count == 0 ? "Direct" : string.Join(" → ", hops.Select(h => h.Name));
    public string TimeHint => At.LocalDateTime.ToString("ddd, MMM d · HH:mm:ss.fff");
    public string ArrivalLabel => $"{Receiver}, {Clock}, {Route}";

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
                Tag(r => r.Rssi!.Value, "Strongest");
            else if (rows.All(r => r.Snr is double d && double.IsFinite(d)))
                Tag(r => r.Snr!.Value, "Clearest");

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
    public string CountLabel => Stations == 1 ? "1 station" : $"{Stations} stations";
    public string Summary => $"{Label} · {CountLabel}";

    internal static ReceptionPath[] Group(IEnumerable<ReceptionRow> rows)
    {
        static string Signature(ReceptionRow row) =>
            string.Join("/", row.Hops.Select(h => h.VerifiedKey ?? "?" + h.Point.Hash?.ToUpperInvariant()));
        return rows.Where(r => !r.Local).GroupBy(Signature, StringComparer.Ordinal)
            .Select(g => new ReceptionPath(g.Key, g.First().Route, g.ToArray()))
            .OrderBy(g => g.Arrivals[0].Hops.Count).ThenByDescending(g => g.Stations)
            .ThenBy(g => g.Key, StringComparer.Ordinal).ToArray();
    }
}

public sealed partial class MessageReceptionViewModel : ViewModelBase
{
    private readonly BeaconService _service;
    private readonly BeaconChatLocal _local;
    private BeaconChannelSummary? _summary;
    private readonly string _radio;
    private readonly bool _outgoing;
    private LocalRelay[] _repeaters = [];
    private IReadOnlyDictionary<string, BeaconObserverLocation> _locations = new Dictionary<string, BeaconObserverLocation>();

    public MessageReceptionViewModel(MessageItemViewModel item, BeaconChatLocal local, BeaconChannelSummary? summary, BeaconService service)
    {
        _local = local;
        _summary = summary;
        _service = service;
        _indexNotice = service.Region.Length == 0 ? "Choose a Beacon region" : summary == null ? "Checking Beacon…" : "";
        _radio = item.Record!.RadioId;
        Conversation = item.Conversation;
        _outgoing = item.IsOutgoing;
        Origin = item.IsOutgoing ? "Me" : item.SenderDisplay;
        var channelName = item.Conversation.Channel?.DisplayName ?? "Channel";
        var scope = service.Region.Length > 0 ? $"{channelName} · {service.Region}" : channelName;
        Caption = $"{scope}   ·   {item.Time.LocalDateTime:MMM d, HH:mm:ss}";
        Body = item.Body;
        Present([]);
    }

    public string Origin { get; }
    public ConversationViewModel Conversation { get; }
    public string Caption { get; }
    public string Body { get; }
    public string PacketHash => _local.PacketHash;
    public string BeaconTitle => _service.Region.Length == 0 ? "Beacon" : $"Beacon · {_service.Region}";
    public int LocalCount => _local.Receptions.Count;
    public string LocalLabel => _outgoing
        ? (LocalCount == 1 ? "1 echo" : $"{LocalCount} echoes")
        : (LocalCount == 1 ? "Heard once" : LocalCount == 2 ? "1 repeat" : $"{LocalCount - 1} repeats");
    [ObservableProperty] private int _beaconCount;
    [ObservableProperty] private string _beaconLabel = "";
    [ObservableProperty] private string _beaconNames = "";
    [ObservableProperty] private string _localNames = "";
    [ObservableProperty] private bool _busy;
    // An absent summary may still be pending. Update this text without rebuilding
    // the local map or clearing the selected route when the regional index arrives.
    private string _indexNotice;
    private string _details = "";
    public string Status
    {
        get => _details.Length == 0 ? _indexNotice : _details;
        private set => SetProperty(ref _details, value);
    }
    internal void UpdateIndexNotice(string message) => SetProperty(ref _indexNotice, message, nameof(Status));
    [ObservableProperty] private string _total = "";
    [ObservableProperty] private IReadOnlyList<ReceptionRow> _timeline = [];
    [ObservableProperty] private bool _timelineExpanded = true;
    [ObservableProperty] private bool _radioDetails;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowUncertainty))]
    private IReadOnlyList<ReceptionRow> _displayRows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private ReceptionRow? _selected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private bool _localOnly;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private bool _beaconOnly;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRoutes)), NotifyPropertyChangedFor(nameof(RouteCaption)),
        NotifyPropertyChangedFor(nameof(RouteChoices))]
    private IReadOnlyList<ReceptionPath> _paths = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteCaption)), NotifyPropertyChangedFor(nameof(HasFocus))]
    private ReceptionPath? _focusedPath;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteChoices))] private bool _choosingRoute;
    public IReadOnlyList<ReceptionPath> RouteChoices => ChoosingRoute ? Paths : [];
    public bool HasRoutes => Paths.Count != 0;
    public string RouteCaption => FocusedPath?.Summary ?? (Paths.Count == 1 ? "1 Beacon route" : $"{Paths.Count} Beacon routes");
    public bool HasFocus => Selected != null || LocalOnly || BeaconOnly || FocusedPath != null;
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
        if (path == FocusedPath) { Filter(false, false); return; }
        Selected = null;
        LocalOnly = BeaconOnly = ChoosingRoute = false;
        FocusedPath = path;
        DisplayRows = path.Arrivals;
    }

    private void Filter(bool local, bool beacon)
    {
        ChoosingRoute = false;
        FocusedPath = null;
        Selected = null;
        LocalOnly = local;
        BeaconOnly = beacon;
        DisplayRows = local || beacon ? Timeline.Where(r => r.Local == local).ToArray() : Timeline;
    }

    [RelayCommand] private void LocalPaths() => Filter(!LocalOnly, false);
    [RelayCommand] private void BeaconPaths()
    {
        if (HasBeacon) Filter(false, !BeaconOnly);
    }
    [RelayCommand] private void ShowAll() => Filter(false, false);
    [RelayCommand] private void FocusArrival(ReceptionRow? row)
    {
        // A stale button may belong to an earlier filter or packet refresh.
        if (row != null && !DisplayRows.Contains(row)) return;
        Selected = ReferenceEquals(Selected, row) ? null : row;
    }

    internal void FocusLocation((double Lat, double Lon) location)
    {
        var rows = DisplayRows.ToHashSet();
        var routes = BuildRoutes();
        var candidates = new List<ReceptionRow>();
        for (var i = 0; i < routes.Count; i++)
        {
            if (!rows.Contains(Timeline[i])) continue;
            var receiver = routes[i].Points[^1];
            if (receiver.Located && receiver.Location == location) candidates.Add(Timeline[i]);
        }
        if (candidates.Count > 0)
        {
            int next = Selected == null ? 0 : candidates.IndexOf(Selected) + 1;
            Selected = next == candidates.Count ? null : candidates[next];
            return;
        }
        var hops = DisplayRows.SelectMany(r => r.Hops)
            .Where(h => h.Point.Located && h.Point.Location == location && h.VerifiedKey != null)
            .DistinctBy(h => h.VerifiedKey).Take(2).ToList();
        if (hops.Count == 1) hops[0].OpenCommand.Execute(null);
    }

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

    internal void RestoreState(MessageReceptionViewModel previous)
    {
        if (Conversation != previous.Conversation || _radio != previous._radio || _service.Region != previous._service.Region ||
            PacketHash != previous.PacketHash || _local.ChannelHash != previous._local.ChannelHash) return;

        RadioDetails = previous.RadioDetails;
        TimelineExpanded = previous.TimelineExpanded;
        Filter(previous.LocalOnly, previous.BeaconOnly && HasBeacon);
        if (previous.FocusedPath is { } path)
            PickRoute(Paths.FirstOrDefault(p => p.Key == path.Key));
        ChoosingRoute = previous.ChoosingRoute && HasRoutes;
        if (previous.Selected is { } old)
            Selected = DisplayRows.FirstOrDefault(r => SameArrival(r, old));
        ScrollOffset = previous.ScrollOffset;
    }

    public Task LoadAsync(CancellationToken ct) => LoadAsync(ct, null, null);

    internal async Task LoadAsync(CancellationToken ct, BeaconChatFeed? feed, BeaconPacket? restored,
        Action? timelineReady = null)
    {
        Busy = true;
        try
        {
            if (_local.Receptions.Any(r => r.Hops.Count > 0))
                _repeaters = await Task.Run(() => LocalRelay.Snapshot(Core.Db.GetContacts(_radio), Core.Db.GetDiscoveredNodes(_radio))
                    .Where(c => c.Type == ContactType.Repeater).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            if (_repeaters.Length > 0 && restored == null) Present([]);
            if (_service.Region.Length == 0) return;
            if (_summary is null && feed?.Service == _service && feed.Error == null &&
                feed.OutsideRecentIndex(_local, DateTimeOffset.UtcNow))
            {
                HistoryChecked = true;
                Status = "Checking Beacon history…";
                (_summary, restored) = await feed.LookupHistoryAsync(_local, ct);
                ct.ThrowIfCancellationRequested();
                if (_summary == null)
                {
                    Status = $"No match in {_service.Region} history";
                    return;
                }
                UpdateIndexNotice("");
            }
            if (_summary is null || !_summary.PacketHash.Equals(_local.PacketHash, StringComparison.OrdinalIgnoreCase)) return;

            Status = "Checking…";
            var packet = restored ?? await _service.GetChannelPacketAsync(_summary.PacketHash, _local.ChannelHash, ct);
            ct.ThrowIfCancellationRequested();
            if (packet?.Receptions is not { Count: > 0 } receipts)
            {
                Status = "No paths reported";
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
            catch (BeaconException) { Status = "Locations unavailable"; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (BeaconException) { Status = "Beacon unavailable"; }
        catch (Exception) { Status = "Some details unavailable"; }
        finally
        {
            Busy = false;
        }
    }

    private void Present(IReadOnlyList<BeaconReception> receipts)
    {
        var first = _local.Receptions.Select(r => r.ReceivedAt).Concat(receipts.Select(r => r.HeardAt)).Min();
        var relays = receipts.SelectMany(r => r.Hops).ToLookup(h => h.Hash, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, BeaconHop>(StringComparer.OrdinalIgnoreCase);
        BeaconHop LocalHop(string hash)
        {
            if (!resolved.TryGetValue(hash, out var hop))
                resolved[hash] = hop = ResolveLocal(hash, relays[hash], _repeaters);
            return hop;
        }
        var rows = new List<ReceptionRow>();
        foreach (var r in _local.Receptions)
            Add(_outgoing ? "My radio · echo" : "My radio", null, r.ReceivedAt, r.Snr, r.Rssi,
                r.Hops.Select(LocalHop));
        foreach (var r in receipts)
            Add(string.IsNullOrEmpty(r.Iata) ? r.ObserverName : $"{r.ObserverName} · {r.Iata}",
                r.ObserverId, r.HeardAt, r.Snr, r.Rssi, r.Hops);

        ReceptionRow.RankSignals(rows);
        Timeline = rows.OrderBy(r => r.At).ToArray();
        var stations = Timeline.Where(r => !r.Local).DistinctBy(r => r.ObserverId).ToArray();
        var receivers = BeaconCount = stations.Length;
        OnPropertyChanged(nameof(HasBeacon));
        var selected = Selected;
        if (!HasBeacon) BeaconOnly = ChoosingRoute = false;
        Paths = ReceptionPath.Group(Timeline);
        if (FocusedPath is { } focused) FocusedPath = Paths.FirstOrDefault(p => p.Key == focused.Key);
        DisplayRows = FocusedPath?.Arrivals ??
            (LocalOnly || BeaconOnly ? Timeline.Where(r => r.Local == LocalOnly).ToArray() : Timeline);
        Selected = selected == null ? null : DisplayRows.FirstOrDefault(r => SameArrival(r, selected));
        BeaconLabel = receivers switch { 0 => "", 1 => "1 station", _ => $"{receivers} stations" };
        BeaconNames = string.Join(", ", stations.Select(r => r.Receiver));
        LocalNames = string.Join(", ", Timeline.Where(r => r.Local)
            .Select(r => r.Hops.Count == 0 ? "Direct" : r.Hops[^1].Name).Distinct());
        var localCount = _local.Receptions.Count;
        Total = $"{localCount} local reception{(localCount == 1 ? "" : "s")}" +
            (receivers == 0 ? "" : $"    ·    {receivers} Beacon receiver{(receivers == 1 ? "" : "s")}    ·    {rows.Count} arrivals");

        void Add(string receiver, string? id, DateTimeOffset time, double? snr, double? rssi, IEnumerable<BeaconHop> hops)
        {
            var signal = string.Join("   ", new[] { snr is null ? "" : $"SNR {snr:0.##} dB",
                rssi is null ? "" : $"RSSI {rssi:0} dBm" }.Where(s => s.Length != 0));
            var delta = time - first;
            var delay = delta == TimeSpan.Zero ? "First" : delta.TotalSeconds < 1 ?
                $"+{delta.TotalMilliseconds:0} ms" : $"+{delta.TotalSeconds:0.###} s";
            rows.Add(new(receiver, id, time, signal, hops.Select(h => new ReceptionHop(_radio, h)).ToArray(), delay)
                { Rssi = rssi, Snr = snr });
        }
    }

    internal static BeaconHop ResolveLocal(string hash, IEnumerable<BeaconHop> remote, IEnumerable<LocalRelay> repeaters)
    {
        var known = repeaters.Where(c => c.Key.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (known is [{ Blocked: true }]) return new(hash, "Unavailable", "none");
        var matches = remote.Where(h => h.Confidence == "high" && h.PublicKey is not null)
            .DistinctBy(h => h.PublicKey).Take(2).ToArray();
        if (known.Length > 1 || matches.Length > 1 || remote.Any(h => h.Confidence == "ambiguous") ||
            (known.Length == 1 && matches.Length == 1 &&
             !known[0].Key.Equals(matches[0].PublicKey, StringComparison.OrdinalIgnoreCase)))
            return new(hash, "Ambiguous", "ambiguous");
        if (matches.Length == 1) return matches[0];
        // A prefix alone isn't proof of location. Keep it out of the map.
        if (known is [var candidate]) return new(hash, $"Possible · {candidate.Name}", "local",
            candidate.Key, candidate.Latitude, candidate.Longitude);
        return new(hash, "Unknown", "none");
    }

    public IReadOnlyList<PropagationRoute> BuildRoutes()
    {
        var self = _radio == Core.RadioId ? Core.SelfInfo : null;
        // Channel text carries a display name without a verified sender identity or GPS fix.
        var origin = new PropagationPoint(Origin, _outgoing ? self?.Latitude : null, _outgoing ? self?.Longitude : null);
        return Timeline.Select(row =>
        {
            var location = row.ObserverId is null ? null : _locations.GetValueOrDefault(row.ObserverId);
            var end = new PropagationPoint(row.Receiver, row.Local ? self?.Latitude : location?.Latitude,
                row.Local ? self?.Longitude : location?.Longitude);
            return new PropagationRoute(row.Receiver, row.At, [origin, .. row.Hops.Select(h => h.Point with { Profile = h.CanOpen ? h : null }), end]);
        }).ToArray();
    }

    // The miniature and its full-screen tools must show the same filtered arrivals,
    // including duplicate copies received on different paths at the same station.
    internal IReadOnlyList<PropagationRoute> VisibleRoutes()
    {
        var routes = BuildRoutes();
        if (DisplayRows == Timeline) return routes;
        var visible = DisplayRows.ToHashSet();
        return routes.Where((_, i) => visible.Contains(Timeline[i])).ToArray();
    }

    [RelayCommand]
    private Task Repeaters() => Guard(() => Services.MapLabTools.InspectAsync(VisibleRoutes()));

    [RelayCommand]
    private Task InspectArrival(ReceptionRow? selected) => Guard(async () =>
    {
        if (selected == null) return;
        var routes = BuildRoutes();
        for (int i = 0; i < Timeline.Count; i++)
            if (ReferenceEquals(Timeline[i], selected))
            {
                await Services.MapLabTools.InspectAsync([routes[i]]);
                return;
            }
    });

    internal PropagationViewModel CreateReplay()
    {
        var routes = VisibleRoutes();
        if (Selected != null)
            for (int i = 0; i < DisplayRows.Count; i++)
                if (DisplayRows[i] == Selected) { routes = [routes[i]]; break; }
        return new($"{Origin}   ·   {Caption}", routes);
    }
}
