using MC1.Core.Data;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>Half-open intervals keep adjacent tests from sharing a reception.</summary>
public readonly record struct ActivityWindow(long StartMs, long EndMs)
{
    public double Hours => (EndMs - StartMs) / 3600000d;

    public static ActivityWindow EndingAt(long inclusiveMs, TimeSpan duration) =>
        new(inclusiveMs + 1 - (long)duration.TotalMilliseconds, inclusiveMs + 1);

    public bool Overlaps(ActivityWindow other) => StartMs < other.EndMs && other.StartMs < EndMs;
}

internal sealed class ActivityReception
{
    public long ReceivedAt { get; init; }
    public double? Snr { get; init; }
    public int? Rssi { get; init; }
    public string? PacketHash { get; init; }
    public int PayloadType { get; init; }
    public int RouteType { get; init; }
    public int PathLength { get; init; }
    public byte[]? PathNodes { get; init; }
    public string? AdvertKey { get; init; }
}

public sealed record ActivityStation(string Key, string Name, double Lat, double Lon)
{
    public bool IsRepeater { get; init; }
    public bool Located => Lat is >= -85.05112878 and <= 85.05112878 && Lon is >= -180 and <= 180 && (Lat != 0 || Lon != 0);
}

public sealed record ActivityCounts(int Total, int Distinct, int Repeats, long LastMs,
    double? MedianSnr, double? MedianRssi, int DirectAdverts,
    double? MinSnr, double? MaxSnr, double? MinRssi, double? MaxRssi)
{
    public double? LastSnr { get; init; }
    public int Unhashed => Total - Distinct - Repeats;
}

public sealed record ActivityRow(ActivityStation Station, ActivityCounts? A, ActivityCounts? B)
{
    public bool Matched => A != null && B != null;
    public double? SnrDelta => B?.MedianSnr - A?.MedianSnr;
    public double? RssiDelta => B?.MedianRssi - A?.MedianRssi;
}

public sealed record ActivitySample(ActivityWindow Window, ActivityCounts Counts, int Identified, int Mapped)
{
    public IReadOnlyList<int> HourlyPackets { get; init; } = [];
    public double PerHour => Counts.Total / Window.Hours;
}

public sealed record ActivityLink(ActivityStation From, ActivityStation To, int Total, int Distinct, int Repeats, long LastMs);

public sealed record RelayTraffic(ActivityWindow Window, ActivityCounts Packets, IReadOnlyList<ActivityRow> Stations);

public sealed record MapActivityReport(ActivitySample A, ActivitySample? B, IReadOnlyList<ActivityRow> Rows,
    IReadOnlyList<ActivityLink> Links)
{
    public RelayTraffic? Relays { get; init; }
    public double? PairedSnrDelta => MapActivity.Median(Rows.Select(r => r.SnrDelta).OfType<double>().ToList());
    public double? PairedRssiDelta => MapActivity.Median(Rows.Select(r => r.RssiDelta).OfType<double>().ToList());
}

public static class MapActivity
{
    private sealed class Counter
    {
        private readonly HashSet<(int, string)> _hashes = [];
        private readonly List<double> _snr = [], _rssi = [];
        private int _total, _repeats, _direct;
        private long _last;
        private double? _lastSnr;

        public void Add(ActivityReception rx, bool link = false)
        {
            _total++;
            if (rx.ReceivedAt >= _last)
            {
                _last = rx.ReceivedAt;
                _lastSnr = !link && rx.Snr is double value && double.IsFinite(value) ? value : null;
            }
            if (!string.IsNullOrWhiteSpace(rx.PacketHash) &&
                !_hashes.Add((rx.PayloadType, rx.PacketHash.ToUpperInvariant()))) _repeats++;
            // The radio measured the final hop, never an intermediate link.
            if (link) return;
            if (rx.PathLength is >= 0 and < 192 && (rx.PathLength & 63) == 0 && rx.AdvertKey != null) _direct++;
            if (rx.Snr is double s && double.IsFinite(s)) _snr.Add(s);
            if (rx.Rssi is int r) _rssi.Add(r);
        }

        // Median sorts the samples before we read the bounds.
        public ActivityCounts Finish() => new(_total, _hashes.Count, _repeats, _last, Median(_snr), Median(_rssi), _direct,
            _snr.Count == 0 ? null : _snr[0], _snr.Count == 0 ? null : _snr[^1],
            _rssi.Count == 0 ? null : _rssi[0], _rssi.Count == 0 ? null : _rssi[^1]) { LastSnr = _lastSnr };
    }

    internal static double? Median(List<double> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        return (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
    }

    public static MapActivityReport Read(AppDatabase db, string radioId, ActivityWindow a,
        ActivityWindow? b = null, CancellationToken cancellation = default, bool includeLinks = true,
        ActivityWindow? relayWindow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radioId);
        if (a.EndMs <= a.StartMs || b is { } other && (other.EndMs <= other.StartMs || a.Overlaps(other)))
            throw new ArgumentException("Choose two non-overlapping time windows with a positive duration.");

        if (relayWindow is { } range && (b != null || range.StartMs < a.StartMs ||
            range.EndMs > a.EndMs || range.StartMs >= range.EndMs))
            throw new ArgumentException("Relay window must be within one activity window.", nameof(relayWindow));

        var index = RepeaterIndex.Load(db, radioId);
        var stations = index.Stations;
        var blocked = index.Blocked;
        var transit = new Dictionary<string, Counter>();
        var packetTotals = new Counter();
        var visited = new HashSet<string>();
        var links = new Dictionary<(string From, string To), Counter>();
        var observed = new HashSet<(string, string)>();
        string? LastHop(ActivityReception rx)
        {
            if (!RepeaterIndex.TryPath(rx.RouteType, rx.PathLength, rx.PathNodes, out var width)) return null;
            if (rx.PathNodes is not { Length: > 0 } path) return rx.AdvertKey;
            string? previous = null, key = null;
            var relays = relayWindow is { } w && rx.ReceivedAt >= w.StartMs && rx.ReceivedAt < w.EndMs;
            var collectEdges = b == null && includeLinks;
            if (collectEdges) observed.Clear();
            if (relays) visited.Clear();
            for (var i = collectEdges || relays ? 0 : path.Length - width; i < path.Length; i += width)
            {
                key = index.Resolve(path, i, width);
                // Reset at every gap. Loops can contain a directed pair twice in one RX.
                var current = key != null && !blocked.Contains(key) && stations[key].Located ? key : null;
                // A loop counts once for each relay per reception. Region totals count each
                // mapped reception once, even if its route contains many resolved hops.
                if (relays && current != null && visited.Add(current))
                {
                    if (visited.Count == 1) packetTotals.Add(rx, link: true);
                    if (!transit.TryGetValue(current, out var relay)) transit[current] = relay = new();
                    relay.Add(rx, link: true);
                }
                if (collectEdges && previous != null && current != null && previous != current && observed.Add((previous, current)))
                {
                    var edge = (previous, current);
                    if (!links.TryGetValue(edge, out var count)) links[edge] = count = new();
                    count.Add(rx, link: true);
                }
                previous = current;
            }
            return key;
        }

        ActivitySample Collect(ActivityWindow window, Dictionary<string, ActivityCounts> results)
        {
            var total = new Counter();
            // Reuse the daily read. Count all receptions, including unidentified hops.
            const long hour = 3_600_000;
            var hourly = window.EndMs - window.StartMs == 24 * hour ? new int[24] : [];
            var counters = new Dictionary<string, Counter>();
            int identified = 0, mapped = 0;
            foreach (var rx in db.ActivityReceptions(radioId, window))
            {
                cancellation.ThrowIfCancellationRequested();
                total.Add(rx);
                if (hourly.Length > 0) hourly[(rx.ReceivedAt - window.StartMs) / hour]++;
                if (LastHop(rx) is not { } key || blocked.Contains(key)) continue;
                identified++;
                if (!stations.TryGetValue(key, out var station))
                    stations[key] = station = new(key, key[..8], 0, 0);
                if (station.Located) mapped++;
                if (!counters.TryGetValue(key, out var counter)) counters[key] = counter = new();
                counter.Add(rx);
            }
            foreach (var (key, counter) in counters) results.Add(key, counter.Finish());
            return new(window, total.Finish(), identified, mapped) { HourlyPackets = hourly };
        }

        var left = new Dictionary<string, ActivityCounts>();
        var right = new Dictionary<string, ActivityCounts>();
        var sampleA = Collect(a, left);
        var sampleB = b is { } second ? Collect(second, right) : null;
        var rows = left.Keys.Union(right.Keys)
            .Select(k => new ActivityRow(stations[k], left.GetValueOrDefault(k), right.GetValueOrDefault(k)))
            .OrderByDescending(r => r.Matched)
            .ThenByDescending(r => (r.A?.Total ?? 0) + (r.B?.Total ?? 0)).ToList();
        var edges = links.Select(pair =>
        {
            var c = pair.Value.Finish();
            return new ActivityLink(stations[pair.Key.From], stations[pair.Key.To], c.Total, c.Distinct, c.Repeats, c.LastMs);
        }).OrderByDescending(l => l.Distinct).ThenByDescending(l => l.LastMs).ToList();
        return new(sampleA, sampleB, rows, edges)
        {
            Relays = relayWindow is { } window ? new(window, packetTotals.Finish(),
                transit.Select(p => new ActivityRow(stations[p.Key], p.Value.Finish(), null))
                    .OrderByDescending(row => row.A!.Distinct).ThenByDescending(row => row.A!.Total).ToArray()) : null
        };
    }
}
