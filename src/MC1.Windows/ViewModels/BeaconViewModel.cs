using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed record BeaconChoice(BeaconNode Node)
{
    public string Title => $"{Node.Name}  ·  {Node.PublicKey[..8]}";
}

public sealed record AdvertChoice(string Hash, DateTimeOffset At, bool Local, bool Network)
{
    public string Title => $"{At.LocalDateTime:MMM d, HH:mm:ss}   ·   {Hash[..8]}   ·   " +
        (Local && Network ? "Both" : Local ? "RX log" : "Beacon");
}

public sealed record PathRow(string Receiver, string Signal, string Details, string Route, bool Uncertain, bool Local);

/// <summary>Opt-in contact panel and radio-independent regional browser. No radio commands or uploads.</summary>
public sealed partial class BeaconViewModel : ViewModelBase
{
    private BeaconService _service;
    private readonly ContactRecord? _contact;
    private CancellationTokenSource? _pending;
    private bool _binding;
    private IReadOnlyList<BeaconLocalAdvert> _local = [];
    private IReadOnlyList<(string Key, string Name)> _known = [];
    private string _key = "";
    private string _origin = "";
    private string _listNotice = "";
    private string _nodeNotice = "";
    private string _localNotice = "";
    private IReadOnlyList<PathRow> _allPaths = [];

    // Bounded, session-only fallback. Cache projected public data only, never a user's RX log or messages.
    private static readonly Dictionary<string, (DateTimeOffset At, object Value)> Cache = new();

    public BeaconViewModel(ContactRecord? contact = null, BeaconService? service = null)
    {
        _contact = contact;
        _service = service ?? new BeaconService(Core.Settings.Current.BeaconRegion);
    }

    internal static string CurrentRegion => BeaconRegion.NormalizeCode(Core.Settings.Current.BeaconRegion);
    internal static async Task<bool> EnsureRegionAsync() =>
        CurrentRegion.Length > 0 || (await RegionPickerViewModel.ChooseAsync() && CurrentRegion.Length > 0);

    // The selected contact can stay open while the user changes region in Settings.
    // Forget any previous comparison and wait for a fresh, explicit public-key lookup.
    internal void UpdateRegion()
    {
        var region = CurrentRegion;
        if (region == _service.Region) return;
        Cancel();
        _service = new BeaconService(region);
        ResetNode();
        Opened = false;
        Notice = Updated = _listNotice = _nodeNotice = "";
        RegionHeard = LocalHeard = NetworkHeard = "—";
        OnPropertyChanged(nameof(RegionLabel));
        OnPropertyChanged(nameof(BrowserHint));
    }

    public string RegionLabel => $"{_service.Region} region";
    public string BrowserHint => $"Recent {_service.Region} repeaters · live.meshcore.ca";
    public bool IsBrowser => _contact is null;
    public bool Standalone { get; init; }
    public Avalonia.Thickness Inset => new(IsBrowser || Standalone ? 20 : 0);
    public static async Task BrowseAsync()
    {
        if (!await EnsureRegionAsync()) return;
        var vm = new BeaconViewModel();
        try
        {
            var start = vm.RefreshCommand.ExecuteAsync(null);
            await AppHost.Dialogs.ShowDialog(vm, $"Beacon · {vm._service.Region} repeaters", 800, 720);
            vm.Cancel();
            await start;
        }
        finally { vm.Cancel(); }
    }

    public void Cancel() => _pending?.Cancel();

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _opened;
    [ObservableProperty] private bool _hasNode;
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _localHeard = "—";
    [ObservableProperty] private string _regionHeard = "—";
    [ObservableProperty] private string _networkHeard = "—";
    [ObservableProperty] private string _updated = "";
    [ObservableProperty] private string _comparison = "";
    [ObservableProperty] private string _packetInfo = "";
    [ObservableProperty] private IReadOnlyList<BeaconChoice> _repeaters = [];
    [ObservableProperty] private BeaconChoice? _selectedNode;
    [ObservableProperty] private IReadOnlyList<AdvertChoice> _adverts = [];
    [ObservableProperty] private AdvertChoice? _selectedAdvert;
    [ObservableProperty] private IReadOnlyList<PathRow> _paths = [];
    [ObservableProperty] private bool _hasShared;
    [ObservableProperty] private bool _hasAdverts;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _moreLabel = "";

    [RelayCommand]
    private void TogglePaths()
    {
        var expand = Paths.Count < _allPaths.Count;
        Paths = expand ? _allPaths : _allPaths.Take(4).ToArray();
        MoreLabel = expand ? "Show fewer paths" : $"Show all {_allPaths.Count} paths";
    }

    partial void OnSelectedNodeChanged(BeaconChoice? value)
    {
        if (!_binding && value is not null)
            _ = RunAsync(ct => LoadNodeAsync(value.Node, value.Node.PublicKey, ct));
    }

    partial void OnSelectedAdvertChanged(AdvertChoice? value)
    {
        if (!_binding && value is not null)
            _ = RunAsync(ct => LoadPathsAsync(value, ct));
    }

    [RelayCommand] private void LastShared() => SelectedAdvert = Adverts.FirstOrDefault(a => a.Network && a.Local);
    [RelayCommand] private void Latest() => SelectedAdvert = Adverts.FirstOrDefault(a => a.Network) ?? Adverts.FirstOrDefault();

    [RelayCommand]
    private async Task Refresh()
    {
        if (_service.Region.Length == 0)
        {
            if (!await EnsureRegionAsync()) return;
            UpdateRegion();
        }
        await RunAsync(LoadAsync);
    }

    private async Task LoadAsync(CancellationToken ct)
    {
        Opened = true;
        Notice = _listNotice = _nodeNotice = "";
        Updated = "";
        if (_contact is not null)
        {
            var key = Convert.ToHexString(_contact.PublicKey);
            var node = await ReadAsync("node:" + key, () => _service.GetNodeAsync(key, ct), ct);
            if (node is null && Notice.Length == 0) Notice = "No exact public key match on Beacon.";
            await LoadNodeAsync(node, key, ct);
            return;
        }

        var list = await ReadAsync("repeaters", () => _service.GetRepeatersAsync(ct), ct);
        if (list is not { Count: > 0 })
        {
            ResetNode();
            Repeaters = [];
            if (Notice.Length == 0) Notice = $"No recent repeaters reported in {_service.Region}. Try another region in Settings.";
            return;
        }
        var priorKey = SelectedNode?.Node.PublicKey;
        _listNotice = Notice;
        _binding = true;
        try
        {
            Repeaters = list.Select(n => new BeaconChoice(n)).ToList();
            SelectedNode = Repeaters.FirstOrDefault(n => n.Node.PublicKey == priorKey) ?? Repeaters[0];
        }
        finally { _binding = false; }
        await LoadNodeAsync(SelectedNode.Node, SelectedNode.Node.PublicKey, ct);
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        Cancel();
        using var source = _pending = new CancellationTokenSource();
        Busy = true;
        try { await work(source.Token); }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception) { if (!source.IsCancellationRequested) Notice = "Could not load this comparison. Refresh to retry."; }
        finally
        {
            if (_pending == source)
            {
                _pending = null;
                Busy = false;
            }
        }
    }

    private async Task<T?> ReadAsync<T>(string key, Func<Task<T>> read, CancellationToken ct) where T : class?
    {
        // A full node key can appear in several regions with different last-heard times.
        key = _service.Region + ":" + key;
        try
        {
            var value = await read();
            ct.ThrowIfCancellationRequested();
            if (value is null) Cache.Remove(key);
            else
            {
                if (Cache.Count >= 96) Cache.Remove(Cache.MinBy(p => p.Value.At).Key);
                Cache[key] = (DateTimeOffset.Now, value);
            }
            return value;
        }
        catch (BeaconException ex)
        {
            ct.ThrowIfCancellationRequested();
            if (Cache.TryGetValue(key, out var saved) && saved.Value is T value)
            {
                Notice = $"{ex.Message} Showing cached data from {saved.At.LocalDateTime:MMM d, HH:mm:ss}.";
                return value;
            }
            Notice = ex.Message;
            return null;
        }
    }

    private void ResetNode()
    {
        HasNode = HasAdverts = HasShared = HasMore = false;
        SelectedAdvert = null;
        Adverts = [];
        Paths = [];
        Comparison = PacketInfo = Summary = _localNotice = "";
        _known = [];
        _local = [];
        _allPaths = [];
    }

    private async Task LoadNodeAsync(BeaconNode? node, string key, CancellationToken ct)
    {
        ResetNode();
        if (IsBrowser) Notice = _listNotice;
        _key = key;
        _origin = node?.Name ?? _contact?.DisplayName ?? "Origin";
        var radio = _contact?.RadioId ?? Core.RadioId;
        if (radio is not null)
        {
            try
            {
                var records = await Task.Run(() =>
                {
                    var log = Core.Db.GetBeaconLocalAdverts(radio, Convert.FromHexString(key), DateTimeOffset.UtcNow.AddDays(-7));
                    var names = log.Count == 0 ? [] : Core.Db.GetContacts(radio)
                        .Select(c => (Key: Convert.ToHexString(c.PublicKey), Name: c.DisplayName))
                        .Concat(Core.Db.GetDiscoveredNodes(radio).Select(d => (Key: Convert.ToHexString(d.PublicKey), Name: d.Name)))
                        .DistinctBy(n => n.Key).ToArray();
                    return (log, names);
                }, ct);
                ct.ThrowIfCancellationRequested();
                (_local, _known) = records;
            }
            catch (Microsoft.Data.Sqlite.SqliteException) { _localNotice = "Local RX log unavailable."; }
        }
        else _localNotice = "Connect a radio to compare against your RX log.";
        if (radio is not null && !Core.Settings.Current.RxLogEnabled) _localNotice = "RX logging is off. Only previously logged adverts can match.";
        var localTime = _local.FirstOrDefault()?.ReceivedAt;
        LocalHeard = localTime is { } t ? Age(t) : radio is null ? "No radio" : "No entry";
        RegionHeard = node?.RegionLastHeard is { } heard ? Age(heard) : "—";
        NetworkHeard = node is null ? "—" : Age(node.LastSeen);
        Summary = node is null ? "Local adverts only" :
            $"{node.Name}  ·  {node.KnownNeighborCount} known neighbours" +
            (string.IsNullOrWhiteSpace(node.Scope) ? "" : $"  ·  {node.Scope}") + (node.Stale ? "  ·  Stale" : "");
        HasNode = true;
        var network = node is null ? null :
            await ReadAsync("adverts:" + key, () => _service.GetAdvertsAsync(node.Id, ct), ct);
        ct.ThrowIfCancellationRequested();
        _nodeNotice = Notice;
        Updated = $"Checked {DateTime.Now:HH:mm:ss}  ·  Local time";
        var all = (network ?? []).Select(a => new AdvertChoice(a.PacketHash, a.HeardAt, false, true))
            .Concat(_local.Select(a => new AdvertChoice(a.PacketHash, a.ReceivedAt, true, false)));
        Adverts = all.GroupBy(a => a.Hash, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AdvertChoice(g.Key, g.Max(a => a.At), g.Any(a => a.Local), g.Any(a => a.Network)))
            .OrderByDescending(a => a.At).ToArray();
        HasShared = Adverts.Any(a => a.Network && a.Local);
        HasAdverts = Adverts.Count != 0;
        _binding = true;
        try { SelectedAdvert = Adverts.FirstOrDefault(a => a.Network) ?? Adverts.FirstOrDefault(); }
        finally { _binding = false; }

        if (SelectedAdvert is { } advert) await LoadPathsAsync(advert, ct);
        else Comparison = "No recent adverts found. " + _localNotice;
    }

    private async Task LoadPathsAsync(AdvertChoice advert, CancellationToken ct)
    {
        Notice = _nodeNotice;
        Paths = [];
        HasMore = false;
        Comparison = "";
        PacketInfo = advert.Hash;
        // Only fetch hashes already returned by Beacon. Never send private RX log identifiers.
        var packet = advert.Network ? await ReadAsync("packet:" + _key + advert.Hash,
            () => _service.GetPacketAsync(advert.Hash, _key, ct), ct) : null;
        ct.ThrowIfCancellationRequested();
        var receptions = packet?.Receptions ?? [];
        var relays = receptions.SelectMany(r => r.Hops).ToLookup(h => h.Hash, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, BeaconHop>(StringComparer.OrdinalIgnoreCase);
        BeaconHop LocalHop(string hash)
        {
            if (!resolved.TryGetValue(hash, out var hop))
                resolved[hash] = hop = ResolveLocal(hash, relays[hash]);
            return hop;
        }
        var rows = new List<PathRow>();
        foreach (var local in _local.Where(x => x.PacketHash.Equals(advert.Hash, StringComparison.OrdinalIgnoreCase)))
        {
            var hops = local.Hops.Select(LocalHop).ToList();
            rows.Add(Row("My radio", local.ReceivedAt, local.Snr, local.Rssi, hops, true));
        }
        foreach (var rx in receptions)
            rows.Add(Row(string.IsNullOrEmpty(rx.Iata) ? rx.ObserverName : $"{rx.ObserverName} · {rx.Iata}",
                rx.HeardAt, rx.Snr, rx.Rssi, rx.Hops, false));
        _allPaths = rows;
        HasMore = rows.Count > 4;
        Paths = rows.Take(4).ToArray();
        MoreLabel = $"Show all {rows.Count} paths";
        var receivers = receptions.Select(r => r.ObserverId).Distinct().Count();
        var match = advert.Local && receivers > 0 ? "Same advert in the local RX log" :
            !advert.Network ? "Local only in this sample" :
            receivers == 0 ? "No verified Beacon paths for this advert" :
            _localNotice.Length > 0 ? _localNotice : "No matching local RX entry";
        Comparison = receivers == 0 ? match : $"{receivers} Beacon receiver{(receivers == 1 ? "" : "s")}  ·  {match}";
        PacketInfo = $"Advert {advert.Hash}  ·  {rows.Count} path{(rows.Count == 1 ? "" : "s")}";
    }

    private BeaconHop ResolveLocal(string hash, IEnumerable<BeaconHop> matching)
    {
        var remote = matching.Distinct().ToArray();
        var names = _known.Where(n => n.Key.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (remote.FirstOrDefault(h => h.Confidence == "ambiguous") is { } ambiguous) return ambiguous;
        if (names.Length > 1 || remote.Count(h => h.Confidence == "high") > 1)
            return new(hash, "Ambiguous", "ambiguous");
        if (names.Length == 1)
        {
            if (remote.Any(h => h.Confidence == "high" && h.Label != names[0].Name))
                return new(hash, "Local and Beacon labels differ", "ambiguous");
            return new(hash, names[0].Name, "high");
        }
        return remote.FirstOrDefault(h => h.Confidence == "high") ?? new(hash, "Unknown", "none");
    }

    private PathRow Row(string receiver, DateTimeOffset time, double? snr, double? rssi, IReadOnlyList<BeaconHop> hops, bool local)
    {
        var via = hops.Select(h => h.Confidence == "high" ? $"{h.Label} [{h.Hash}]" : $"? {h.Hash} ({h.Label})");
        var route = string.Join("  →  ", new[] { _origin }.Concat(via).Append(receiver));
        var signal = string.Join("   ", new[] { snr is { } s ? $"SNR {s:0.##} dB" : "",
            rssi is { } r ? $"RSSI {r:0} dBm" : "" }.Where(x => x.Length > 0));
        var count = hops.Count == 0 ? "Direct" : $"{hops.Count} hop{(hops.Count == 1 ? "" : "s")} · {hops[0].Hash.Length / 2}-byte IDs";
        return new(receiver, signal, $"{time.LocalDateTime:MMM d, HH:mm:ss}  ·  {count}", route, hops.Any(h => h.Confidence != "high"), local);
    }

    private static string Age(DateTimeOffset time) => $"{Formatters.Ago(time)}\n{time.LocalDateTime:MMM d, HH:mm:ss}";
}
