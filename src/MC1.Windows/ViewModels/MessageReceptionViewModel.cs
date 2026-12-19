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
        ? "Possible local match. Open this candidate’s Beacon history."
        : "Open this repeater’s Beacon history.";
    public PropagationPoint Point { get; } = hop.Confidence == "local" ? new(hop.Label, null, null) { Hash = hop.Hash }
        : new(hop.Label, hop.Latitude, hop.Longitude) { Hash = hop.Hash };
    internal PropagationPoint? Candidate { get; } = hop.Confidence == "local" && hop.PublicKey is { Length: 64 } &&
        new PropagationPoint(hop.Label, hop.Latitude, hop.Longitude) { Hash = hop.Hash } is { Located: true } estimate
        ? estimate : null;
    internal string? VerifiedKey { get; } = hop.Confidence == "high" && hop.PublicKey is { Length: 64 } key
        ? key.ToUpperInvariant() : null;

    [RelayCommand]
    private Task Open() => Guard(async () =>
    {
        if (!CanOpen || !await BeaconViewModel.EnsureRegionAsync()) return;
        var key = Convert.FromHexString(hop.PublicKey!);
        // An external repeater can be inspected without adding it to the radio or database.
        var contact = Core.Db.GetContactByKey(radioId, key) ?? new ContactRecord
        {
            RadioId = radioId, PublicKey = key, Name = hop.Label, Type = (int)ContactType.Repeater
        };
        var vm = new BeaconViewModel(contact) { Standalone = true };
        var load = vm.RefreshCommand.ExecuteAsync(null);
        try { await AppHost.Dialogs.ShowDialog(vm, $"{contact.DisplayName} · {contact.ShortKey} · Beacon", 745, 680); }
        finally { vm.Cancel(); await load; }
    }, "Could not open repeater");
}

public sealed record ReceptionRow(string Receiver, string? ObserverId, DateTimeOffset At, string Signal,
    IReadOnlyList<ReceptionHop> Hops, string Delay)
{
    public string Clock => At.LocalDateTime.ToString("HH:mm:ss.fff");
    public string HopCount => Hops.Count switch { 0 => "Direct", 1 => "1 hop", _ => $"{Hops.Count} hops" };
    public string Via => Hops.Count == 0 ? "Direct" : $"Via {Hops[^1].Label}";
    public bool Local => ObserverId is null;
    public string Route { get; } = Hops.Count == 0 ? "Direct" : string.Join(" → ", Hops.Select(h => h.Name));
    public string TimeHint => At.LocalDateTime.ToString("ddd, MMM d · HH:mm:ss.fff");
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
    [ObservableProperty] private int _page;
    public bool Comparing
    {
        get => Page == 1;
        set => Page = value ? 1 : 0;
    }
    partial void OnPageChanged(int value) => OnPropertyChanged(nameof(Comparing));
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

    internal bool Matches(BeaconChatLocal packet, BeaconChannelSummary? summary) =>
        _summary == summary && _local.PacketHash == packet.PacketHash && _local.ChannelHash == packet.ChannelHash &&
        _local.Receptions.Count == packet.Receptions.Count && _local.Receptions.Zip(packet.Receptions).All(pair =>
            pair.First.ReceivedAt == pair.Second.ReceivedAt && pair.First.Snr == pair.Second.Snr &&
            pair.First.Rssi == pair.Second.Rssi && pair.First.Hops.SequenceEqual(pair.Second.Hops));

    internal void RestorePair(PathComparisonViewModel previous)
    {
        if (Comparison is not { } current) return;
        ArrivalChoice? Find(ArrivalChoice old) => current.Choices.FirstOrDefault(c =>
            c.Row.ObserverId == old.Row.ObserverId && c.Row.At == old.Row.At &&
            c.Row.Hops.Select(h => h.Point.Hash).SequenceEqual(old.Row.Hops.Select(h => h.Point.Hash)));
        if (Find(previous.A) is { } a && Find(previous.B) is { } b && a.Index != b.Index)
        {
            current.IndexA = a.Index;
            current.IndexB = b.Index;
        }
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

        Paths = rows.OrderByDescending(r => r.Local).ThenBy(r => r.At).ToArray();
        Timeline = rows.OrderBy(r => r.At).ToArray();
        var stations = Timeline.Where(r => !r.Local).DistinctBy(r => r.ObserverId).ToArray();
        var receivers = BeaconCount = stations.Length;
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
            rows.Add(new(receiver, id, time, signal, hops.Select(h => new ReceptionHop(_radio, h)).ToArray(), delay));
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

    [RelayCommand]
    private Task Compare(ReceptionRow? selected) => OpenComparison(selected, false);

    [RelayCommand]
    private Task Export() => OpenComparison(null, true);

    [RelayCommand]
    private Task Repeaters() => Guard(() => Services.MapLabTools.InspectAsync(BuildRoutes()));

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
        var map = new PropagationViewModel($"{Origin}   ·   {Caption}", BuildRoutes());
        await AppHost.Dialogs.ShowDialog(map, "Message propagation", 980, 690);
    }, "Could not replay paths");
}
