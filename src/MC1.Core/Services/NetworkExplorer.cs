using MC1.Core.Data;
using MeshCore;

namespace MC1.Core.Services;

public sealed class ExplorerStation(ActivityStation station)
{
    public ActivityStation Station { get; } = station;
    public bool Favourite { get; internal set; }
    public bool Watched { get; internal set; }
    public long LastHeard { get; internal set; }
    public int Seen { get; internal set; }
    public int FinalHops { get; internal set; }
    public int SharedBy { get; internal set; }
    public double? Signal { get; internal set; }
    public double? ChangeDb { get; internal set; }
    public long? FirstMv { get; internal set; }
    public long? LastMv { get; internal set; }
    public long BatteryAt { get; internal set; }
    public long FirstBatteryAt { get; internal set; }
    public long? Uptime { get; internal set; }
    public long UptimeAt { get; internal set; }
    public long Latest => Math.Max(LastHeard, Math.Max(UptimeAt, BatteryAt));
}

public sealed class ExplorerRoute(IReadOnlyList<ActivityStation> hops)
{
    public IReadOnlyList<ActivityStation> Hops => hops;
    public int Receptions { get; internal set; }
    public long LastHeard { get; internal set; }
    public int AlternativeGroups { get; internal set; }
    public int DirectCopies { get; internal set; }
    public IReadOnlyDictionary<ExplorerRoute, int> Alternatives => _alternatives;
    private readonly Dictionary<ExplorerRoute, int> _alternatives = [];
    internal void Relate(ExplorerRoute other)
    {
        if (other == this || (_alternatives.Count >= 24 && !_alternatives.ContainsKey(other))) return;
        _alternatives[other] = _alternatives.GetValueOrDefault(other) + 1;
    }
}

public sealed record ExplorerLink(ActivityStation From, ActivityStation To, int Count);

public sealed record NetworkReport(
    ActivityWindow Window, IReadOnlyDictionary<string, ExplorerStation> Stations,
    IReadOnlyList<ExplorerRoute> Routes, IReadOnlyList<ExplorerLink> Links,
    int Receptions, int ResolvedGroups, int AlternativeGroups, bool RoutesLimited);

/// <summary>
/// A read-only projection of the selected radio's retained RX history. Every read uses
/// the local identity index, even when the radio is offline. No sender or message text is read.
/// </summary>
public static class NetworkExplorer
{
    private const int RouteLimit = 4096;
    private const long MatchMs = 90_000;

    // Group only matching hashes of the same type within a short interval.
    // Unknown hops disqualify the group from route/dependency inference.
    private sealed class Group(long at)
    {
        public long At => at;
        public bool Unknown;
        public bool Direct;
        public HashSet<ExplorerRoute> Paths { get; } = new(ReferenceEqualityComparer.Instance);
    }

    public static NetworkReport Build(AppDatabase db, string radio, ActivityWindow window,
        string? watched = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radio);
        if (window.StartMs < 0 || window.EndMs <= window.StartMs)
            throw new ArgumentOutOfRangeException(nameof(window));
        token.ThrowIfCancellationRequested();
        var index = RepeaterIndex.Load(db, radio);
        var stations = index.Stations.Values.Where(s => !index.Blocked.Contains(s.Key))
            .ToDictionary(s => s.Key, s => new ExplorerStation(s)
            {
                Watched = s.IsRepeater && s.Key.Equals(watched, StringComparison.OrdinalIgnoreCase)
            }, StringComparer.OrdinalIgnoreCase);
        foreach (var contact in db.GetContacts(radio))
            if (contact.IsFavorite && stations.TryGetValue(contact.PublicKeyHex, out var item))
                item.Favourite = true;
        foreach (var point in db.NetworkHealth(radio, window.StartMs, window.EndMs))
        {
            token.ThrowIfCancellationRequested();
            if (!stations.TryGetValue(point.StationKey, out var item)) continue;
            if (point.BatteryMv is > 0 and <= 65535)
            {
                if (item.FirstMv == null) item.FirstBatteryAt = point.CapturedAt;
                item.FirstMv ??= point.BatteryMv;
                item.LastMv = point.BatteryMv;
                item.BatteryAt = point.CapturedAt;
            }
            if (point.Uptime is >= 0 and <= uint.MaxValue)
            {
                item.Uptime = point.Uptime;
                item.UptimeAt = point.CapturedAt;
            }
        }

        var routes = new Dictionary<string, ExplorerRoute>();
        var edges = new Dictionary<(string From, string To), int>();
        var signals = new Dictionary<string, List<double>>();
        var before = new Dictionary<string, int>();
        var middle = window.StartMs + (window.EndMs - window.StartMs) / 2;
        var active = new Dictionary<(int, string), Group>();
        var expiry = new Queue<(int, string)>();
        var seen = new HashSet<string>();
        var observed = new HashSet<(string, string)>();
        var chain = new List<ActivityStation>();
        int received = 0, resolved = 0, alternatives = 0;
        var limited = false;

        void Finish(Group group)
        {
            if (group.Unknown || group.Paths.Count == 0) return;
            resolved++;
            if (group.Paths.Count + (group.Direct ? 1 : 0) > 1)
            {
                alternatives++;
                foreach (var path in group.Paths)
                {
                    path.AlternativeGroups++;
                    if (group.Direct) path.DirectCopies++;
                    foreach (var peer in group.Paths.Take(25)) path.Relate(peer);
                }
            }
            // A direct copy bypasses every relay. An advert sender is not a relay.
            if (group.Direct) return;
            var common = group.Paths.First().Hops.Select(s => s.Key).ToHashSet();
            foreach (var path in group.Paths.Skip(1)) common.IntersectWith(path.Hops.Select(s => s.Key));
            foreach (var relay in common) stations[relay].SharedBy++;
        }

        foreach (var rx in db.ActivityReceptions(radio, window, chronological: true))
        {
            token.ThrowIfCancellationRequested();
            received++;
            if (rx.RouteType != (int)RouteType.Flood && rx.RouteType != (int)RouteType.TcFlood) continue;
            while (expiry.TryPeek(out var id) && rx.ReceivedAt - active[id].At > MatchMs)
            {
                Finish(active[id]);
                active.Remove(expiry.Dequeue());
            }
            Group? group = null;
            if (!string.IsNullOrWhiteSpace(rx.PacketHash))
            {
                var identity = (rx.PayloadType, rx.PacketHash.ToUpperInvariant());
                if (!active.TryGetValue(identity, out group))
                {
                    active[identity] = group = new(rx.ReceivedAt);
                    expiry.Enqueue(identity);
                }
            }
            if (!RepeaterIndex.TryPath(rx.RouteType, rx.PathLength, rx.PathNodes, out var width))
            {
                if (group != null) group.Unknown = true;
                continue;
            }
            seen.Clear();
            observed.Clear();
            chain.Clear();
            var last = rx.AdvertKey == null ? null : stations.GetValueOrDefault(rx.AdvertKey);
            if (last != null) seen.Add(last.Station.Key);
            if (rx.PathNodes is { Length: > 0 } nodes)
            {
                for (int i = 0; i < nodes.Length; i += width)
                {
                    var key = index.Resolve(nodes, i, width);
                    var here = key == null ? null : stations.GetValueOrDefault(key);
                    if (here != null)
                    {
                        seen.Add(here.Station.Key);
                        chain.Add(here.Station);
                        if (last != null && last != here)
                        {
                            var pair = (last.Station.Key, here.Station.Key);
                            if (observed.Add(pair)) edges[pair] = edges.GetValueOrDefault(pair) + 1;
                        }
                    }
                    last = here; // A missing, ambiguous or blocked relay breaks the link.
                }
                if (chain.Count == nodes.Length / width)
                {
                    var routeId = string.Concat(chain.Select(h => h.Key));
                    if (!routes.TryGetValue(routeId, out var route))
                    {
                        if (routes.Count < RouteLimit) routes[routeId] = route = new(chain.ToArray());
                        else limited = true;
                    }
                    if (route != null)
                    {
                        route.Receptions++;
                        route.LastHeard = rx.ReceivedAt;
                        group?.Paths.Add(route);
                    }
                    else if (group != null) group.Unknown = true;
                }
                else if (group != null) group.Unknown = true;
            }
            else if (group != null) group.Direct = true;

            foreach (var key in seen)
            {
                stations[key].Seen++;
                stations[key].LastHeard = rx.ReceivedAt;
            }
            // RSSI/SNR is measured by this receiver on the final hop only.
            if (last == null) continue;
            last.FinalHops++;
            if (rx.Snr is not double snr || !double.IsFinite(snr)) continue;
            var final = last.Station.Key;
            if (!signals.TryGetValue(final, out var samples)) signals[final] = samples = [];
            samples.Add(snr);
            if (rx.ReceivedAt < middle) before[final] = samples.Count;
        }
        foreach (var group in active.Values) Finish(group);
        foreach (var (key, samples) in signals)
        {
            var split = before.GetValueOrDefault(key);
            if (split >= 3 && samples.Count - split >= 3)
                stations[key].ChangeDb = MapActivity.Median(samples[split..]) - MapActivity.Median(samples[..split]);
            stations[key].Signal = MapActivity.Median(samples);
        }
        return new(window, stations, routes.Values.OrderByDescending(r => r.Receptions)
                .ThenByDescending(r => r.LastHeard).ToArray(),
            edges.OrderByDescending(kv => kv.Value).Select(kv =>
                new ExplorerLink(stations[kv.Key.From].Station, stations[kv.Key.To].Station, kv.Value)).ToArray(),
            received, resolved, alternatives, limited);
    }
}
