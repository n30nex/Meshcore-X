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
    internal PropagationPoint? Candidate { get; } = hop.Confidence == "local" && hop.PublicKey is { Length: 64 } &&
        new PropagationPoint(hop.Label, hop.Latitude, hop.Longitude) { Hash = hop.Hash } is { Located: true } estimate
        ? estimate : null;
    internal string? VerifiedKey { get; } = hop.Confidence == "high" && hop.PublicKey is { Length: 64 } key
        ? key.ToUpperInvariant() : null;

    [RelayCommand]
    private Task Open() => Guard(async () =>
    {
        if (!CanOpen || Core.Messages.ScreenLocked || Core.RadioId != radioId) return;
        var key = Convert.FromHexString(hop.PublicKey!);
        // An external repeater can be inspected without adding it to the radio or database.
        var contact = Core.Db.GetContactByKey(radioId, key) ?? new ContactRecord
        {
            RadioId = radioId, PublicKey = key, Name = hop.Label, Type = (int)ContactType.Repeater,
            Latitude = hop.Latitude ?? 0, Longitude = hop.Longitude ?? 0
        };
        if (!contact.IsBlocked) await ContactProfile.OpenAsync(contact);
    }, "Could not open repeater");
}

public sealed partial class ReceptionRow(string receiver, string? observerId, DateTimeOffset at, string signal,
    IReadOnlyList<ReceptionHop> hops, string delay) : ObservableObject
{
    public string Receiver { get; } = receiver;
    public string? ObserverId { get; } = observerId;
    public DateTimeOffset At { get; } = at;
    public string Signal { get; } = signal;
    public IReadOnlyList<ReceptionHop> Hops { get; } = hops;
    public string Delay { get; } = delay;
    public double? Rssi { get; init; }
    public double? Snr { get; init; }
    public string SignalTag { get; internal set; } = "";
    public bool HasTag => SignalTag.Length > 0;
    public bool Uncertain { get; } = hops.Any(h => h.VerifiedKey == null);
    [ObservableProperty] private bool _highlighted;
    public string Clock => At.LocalDateTime.ToString("HH:mm:ss.fff");
    public string HopCount => Hops.Count switch { 0 => "Direct", 1 => "1 hop", _ => $"{Hops.Count} hops" };
    public string Via => Hops.Count == 0 ? "Direct" : $"Via {Hops[^1].Name}";
    public bool Local => ObserverId is null;
    public string Route { get; } = hops.Count == 0 ? "Direct" : string.Join(" → ", hops.Select(h => h.Name));
    public string TimeHint => At.LocalDateTime.ToString("ddd, MMM d · HH:mm:ss.fff");

    // Compare final-hop levels only within one receiver. RSSI measures strength,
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

public sealed partial class MessageReceptionViewModel : ViewModelBase
{
    private readonly BeaconService _service;
    private readonly BeaconChatLocal _local;
    private readonly BeaconChannelSummary? _summary;
    private readonly string _radio;
    private readonly string _channelName;
    private readonly bool _outgoing;
    private LocalRelay[] _repeaters = [];
    private IReadOnlyDictionary<string, BeaconObserverLocation> _locations = new Dictionary<string, BeaconObserverLocation>();

    public MessageReceptionViewModel(MessageItemViewModel item, BeaconChatLocal local, BeaconChannelSummary? summary, BeaconService service)
    {
        _local = local;
        _summary = summary;
        _service = service;
        _radio = item.Record!.RadioId;
        Conversation = item.Conversation;
        _outgoing = item.IsOutgoing;
        Origin = item.IsOutgoing ? "Me" : item.SenderDisplay;
        _channelName = item.Conversation.Channel?.DisplayName ?? "Channel";
        var scope = service.Region.Length > 0 ? $"{_channelName} · {service.Region}" : _channelName;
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
    [ObservableProperty] private int _page;
    public bool Comparing
    {
        get => Page == 1;
        set => Page = value ? 1 : 0;
    }
    partial void OnPageChanged(int value)
    {
        if (value == 1 && Comparison != null && HasFocus && (Selected ?? DisplayRows.FirstOrDefault()) is { } row)
            Comparison.SuggestFor(row);
        OnPropertyChanged(nameof(Comparing));
        OnPropertyChanged(nameof(ShowUncertainty));
    }
    public int LocalCount => _local.Receptions.Count;
    public string LocalLabel => _outgoing
        ? (LocalCount == 1 ? "1 echo" : $"{LocalCount} echoes")
        : (LocalCount == 1 ? "Heard once" : LocalCount == 2 ? "1 repeat" : $"{LocalCount - 1} repeats");
    [ObservableProperty] private int _beaconCount;
    [ObservableProperty] private string _beaconLabel = "";
    [ObservableProperty] private string _beaconNames = "";
    [ObservableProperty] private string _localNames = "";
    [ObservableProperty] private PathComparisonViewModel? _comparison;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _total = "";
    [ObservableProperty] private IReadOnlyList<ReceptionRow> _paths = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanCompare))]
    private IReadOnlyList<ReceptionRow> _timeline = [];
    public bool CanCompare => Timeline.Count >= 2;
    [ObservableProperty] private bool _radioDetails;
    [ObservableProperty] private IReadOnlyList<ReceptionRow> _displayRows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private ReceptionRow? _selected;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private bool _localOnly;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFocus))]
    private bool _beaconOnly;
    public bool HasFocus => Selected != null || LocalOnly || BeaconOnly;
    public bool HasBeacon => BeaconCount > 0;
    public bool ShowUncertainty => !Comparing && DisplayRows.Any(r => r.Uncertain);

    partial void OnSelectedChanged(ReceptionRow? oldValue, ReceptionRow? newValue)
    {
        if (oldValue != null) oldValue.Highlighted = false;
        if (newValue != null) newValue.Highlighted = true;
    }

    private void Filter(bool local, bool beacon)
    {
        Comparing = false;
        Selected = null;
        LocalOnly = local;
        BeaconOnly = beacon;
        DisplayRows = local || beacon ? Timeline.Where(r => r.Local == local).ToArray() : Timeline;
        OnPropertyChanged(nameof(ShowUncertainty));
    }

    [RelayCommand] private void LocalPaths() => Filter(!LocalOnly, false);
    [RelayCommand] private void BeaconPaths()
    {
        if (HasBeacon) Filter(false, !BeaconOnly);
    }
    [RelayCommand] private void ShowAll() => Filter(false, false);
    [RelayCommand] private void FocusArrival(ReceptionRow? row)
    {
        Comparing = false;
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

    internal void RestoreState(MessageReceptionViewModel previous, bool forceComparison = false)
    {
        if (Conversation != previous.Conversation || _radio != previous._radio || _service.Region != previous._service.Region ||
            PacketHash != previous.PacketHash || _local.ChannelHash != previous._local.ChannelHash) return;

        RadioDetails = previous.RadioDetails;
        Filter(previous.LocalOnly, previous.BeaconOnly && HasBeacon);
        if (previous.Selected is { } old)
            Selected = DisplayRows.FirstOrDefault(r => SameArrival(r, old));
        Comparing = forceComparison || (previous.Comparing && CanCompare);
        if (Comparing == previous.Comparing) ScrollOffset = previous.ScrollOffset;
        if (previous.Comparison is { } pair) RestorePair(pair);
    }

    private void RestorePair(PathComparisonViewModel previous)
    {
        if (Comparison is not { } current) return;
        var a = current.Choices.FirstOrDefault(c => SameArrival(c.Row, previous.A.Row));
        var b = current.Choices.FirstOrDefault(c => SameArrival(c.Row, previous.B.Row));
        if (a != null) current.IndexA = a.Index;
        if (b != null && a != b) current.IndexB = b.Index;
        current.ShowEstimates = previous.ShowEstimates && current.HasEstimates;
    }

    public async Task LoadAsync(CancellationToken ct)
    {
        Busy = true;
        try
        {
            if (_local.Receptions.Any(r => r.Hops.Count > 0))
                _repeaters = await Task.Run(() => LocalRelay.Snapshot(Core.Db.GetContacts(_radio), Core.Db.GetDiscoveredNodes(_radio))
                    .Where(c => c.Type == ContactType.Repeater).ToArray(), ct);
            ct.ThrowIfCancellationRequested();
            if (_repeaters.Length > 0) Present([]);
            if (_service.Region.Length == 0)
            {
                Status = "Choose a Beacon region";
                return;
            }
            if (_summary is null || !_summary.PacketHash.Equals(_local.PacketHash, StringComparison.OrdinalIgnoreCase))
            {
                Status = $"No match in {_service.Region}";
                return;
            }

            Status = "Checking…";
            var packet = await _service.GetChannelPacketAsync(_summary.PacketHash, _local.ChannelHash, ct);
            ct.ThrowIfCancellationRequested();
            if (packet?.Receptions is not { Count: > 0 } receipts)
            {
                Status = "No paths reported";
                return;
            }
            Present(receipts);
            Status = "";
            try { _locations = await _service.GetObserverLocationsAsync(receipts.Select(r => r.Iata), ct); }
            catch (BeaconException) { Status = "Locations unavailable"; }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (BeaconException) { Status = "Beacon unavailable"; }
        catch (Exception) { Status = "Some details unavailable"; }
        finally
        {
            if (CanCompare && !ct.IsCancellationRequested)
                Comparison = new PathComparisonViewModel(Timeline, BuildRoutes());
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
        Paths = rows.OrderByDescending(r => r.Local).ThenBy(r => r.At).ToArray();
        Timeline = rows.OrderBy(r => r.At).ToArray();
        var stations = Timeline.Where(r => !r.Local).DistinctBy(r => r.ObserverId).ToArray();
        var receivers = BeaconCount = stations.Length;
        OnPropertyChanged(nameof(HasBeacon));
        var selected = Selected;
        if (!HasBeacon) BeaconOnly = false;
        DisplayRows = LocalOnly || BeaconOnly ? Timeline.Where(r => r.Local == LocalOnly).ToArray() : Timeline;
        Selected = selected == null ? null : DisplayRows.FirstOrDefault(r => SameArrival(r, selected));
        OnPropertyChanged(nameof(ShowUncertainty));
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
        // Only the optional estimates layer may use this unconfirmed position.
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
            return new PropagationRoute(row.Receiver, row.At, [origin, .. row.Hops.Select(h => h.Point), end]);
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
    private Task Compare(ReceptionRow? selected) => OpenComparison(selected, false);

    [RelayCommand]
    private Task Export() => OpenComparison(null, true);

    [RelayCommand]
    private Task Repeaters() => Guard(() => Services.MapLabTools.InspectAsync(
        Comparing && Comparison != null ? Comparison.Pair.Routes : VisibleRoutes()));

    private Task OpenComparison(ReceptionRow? selected, bool preview) => Guard(async () =>
    {
        if (!CanCompare || Busy || Core.Messages.ScreenLocked || _radio != Core.RadioId) return;
        var vm = Comparison ??= new PathComparisonViewModel(Timeline, BuildRoutes());
        if (selected != null && vm.Choices.FirstOrDefault(c => ReferenceEquals(c.Row, selected)) is { } chosen)
            vm.IndexB = chosen.Index;
        var view = new Views.PathComparisonView { DataContext = vm, StartWithPreview = preview };
        await AppHost.Dialogs.ShowDialog(view, $"{_channelName} · Compare paths", 1020, 730);
    }, "Could not compare paths");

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

    [RelayCommand]
    private Task Replay() => Guard(async () =>
    {
        if (Comparing && Comparison != null)
        {
            await Comparison.ReplayCommand.ExecuteAsync(null);
            return;
        }
        var map = new PropagationViewModel($"{Origin}   ·   {Caption}", VisibleRoutes());
        if (Selected != null)
            for (var i = 0; i < DisplayRows.Count; i++)
                if (DisplayRows[i] == Selected) { map.SelectedIndex = i; break; }
        await AppHost.Dialogs.ShowDialog(map, "Message propagation", 980, 690);
    }, "Could not replay paths");
}
