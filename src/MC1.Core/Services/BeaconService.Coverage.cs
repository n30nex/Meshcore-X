using System.Runtime.CompilerServices;

namespace MC1.Core.Services;

public sealed partial class BeaconService
{
    // One service belongs to one region. Only retain public packet summaries, never local messages.
    private sealed record Snapshot(DateTimeOffset CheckedAt, IReadOnlyDictionary<string, BeaconChannelSummary> Packets);
    private volatile Snapshot? _snapshot;
    private sealed record ObserverSnapshot(string Areas, long LoadedAt, IReadOnlyDictionary<string, BeaconObserverLocation> Locations);
    private volatile ObserverSnapshot[] _observers = [];
    private readonly SemaphoreSlim _observerFetch = new(1, 1);

    /// <summary>
    /// Recent channel-text packets reported in the selected region. Counts and times are network-wide.
    /// A miss in this bounded sample says nothing about whether the message was delivered.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, BeaconChannelSummary>> GetChannelIndexAsync(
        CancellationToken ct = default, bool incremental = false)
    {
        ct.ThrowIfCancellationRequested();
        // A manual refresh always starts a new full scan. A chat opened while that
        // scan is in progress can join it instead of racing it with an older cursor.
        var epoch = incremental ? Volatile.Read(ref _manualRefresh) : Interlocked.Increment(ref _manualRefresh);
        return await _indexReads.ReadAsync(epoch,
            token => FetchIndexAsync(incremental, token), ct).ConfigureAwait(false);
    }

    private readonly InFlight<int, IReadOnlyDictionary<string, BeaconChannelSummary>> _indexReads = new();
    private readonly object _indexGate = new();
    private int _manualRefresh;
    private long _indexGeneration;

    /// <summary>Validated rows available before an automatic refresh finishes. May run on a worker.
    /// Subscribe for the duration of an active refresh only. The returned index remains authoritative.</summary>
    public event Action<IReadOnlyList<BeaconChannelSummary>>? ChannelPageReady;

    private async Task<IReadOnlyDictionary<string, BeaconChannelSummary>> FetchIndexAsync(bool incremental,
        CancellationToken ct)
    {
        long generation;
        lock (_indexGate) generation = ++_indexGeneration;
        var index = new Dictionary<string, BeaconChannelSummary>(StringComparer.OrdinalIgnoreCase);
        var now = DateTimeOffset.UtcNow;
        var cutoff = now.AddHours(-48);
        var since = cutoff.ToUnixTimeMilliseconds();
        // Revisit the last few minutes to pick up late observers without rereading two days
        // of traffic every time the foreground chat refreshes. A manual refresh starts over.
        if (incremental && _snapshot is { } prior && prior.CheckedAt <= now && prior.CheckedAt > now.AddMinutes(-30))
        {
            since = prior.CheckedAt.AddMinutes(-5).ToUnixTimeMilliseconds();
            index.EnsureCapacity(prior.Packets.Count);
            foreach (var item in prior.Packets.Values)
                if (item.FirstHeard >= cutoff) index[item.PacketHash] = item;
        }
        var until = now.ToUnixTimeMilliseconds();
        await ReadSummariesAsync(index, since, until, 8, ct, incremental ? generation : null).ConfigureAwait(false);
        if (index.Count > 1600)
            index = index.Values.OrderByDescending(p => p.FirstHeard).Take(1600)
                .ToDictionary(p => p.PacketHash, StringComparer.OrdinalIgnoreCase);
        ct.ThrowIfCancellationRequested();
        lock (_indexGate)
            if (generation == _indexGeneration) _snapshot = new(now, index);
        return index;
    }

    /// <summary>One small regional slice for a selected older packet. Keep this independent of
    /// the rolling channel index so looking back never advances the live refresh cursor.</summary>
    public async Task<IReadOnlyDictionary<string, BeaconChannelSummary>> GetChannelHistoryAsync(
        DateTimeOffset at, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        // Round to a five-minute UTC block, padded for the matcher's two minutes of
        // clock skew on both sides. Never send the local packet ID or exact arrival time.
        const long block = 300_000;
        var start = at.ToUnixTimeMilliseconds() / block * block;
        var index = new Dictionary<string, BeaconChannelSummary>(StringComparer.OrdinalIgnoreCase);
        await ReadSummariesAsync(index, start - 120_000, start + block + 120_000, 2, ct).ConfigureAwait(false);
        return index;
    }

    private async Task ReadSummariesAsync(Dictionary<string, BeaconChannelSummary> index,
        long since, long until, int pages, CancellationToken ct, long? generation = null)
    {
        var route = $"packets?iata={Region}&payloadType={ChannelTextType}&limit=200&since={since}&until={until}";
        await foreach (var (items, more) in ReadBatchesAsync<PacketSummary>(route, pages, ct).ConfigureAwait(false))
        {
            List<BeaconChannelSummary>? batch = more && generation.HasValue && ChannelPageReady != null ? [] : null;
            foreach (var row in items)
            {
                if (row is null) continue;
                if (row.PayloadType != ChannelTextType || !Hex(row.PacketHash, 16) || row.ObservationCount < 1 ||
                    !ValidTime(row.FirstHeardAt) || row.FirstHeardAt < since || row.FirstHeardAt > until || !ValidTime(row.LastHeardAt)) continue;

                // Beacon counts one retained observation per (packet hash, observer ID). A repeated
                // row on a moving page is another snapshot of the same count and must never be summed.
                var hash = row.PacketHash!.ToUpperInvariant();
                var first = TimeOf(row.FirstHeardAt);
                var last = TimeOf(row.LastHeardAt);
                // The server's two clocks occasionally put lastHeardAt earlier than firstHeardAt.
                if (last < first) (first, last) = (last, first);
                var count = row.ObservationCount;
                if (index.TryGetValue(hash, out var previous))
                {
                    count = Math.Max(count, previous.ObserverCount);
                    if (previous.FirstHeard < first) first = previous.FirstHeard;
                    if (previous.LastHeard > last) last = previous.LastHeard;
                }
                if (previous is null || previous.ObserverCount != count ||
                    previous.FirstHeard != first || previous.LastHeard != last)
                    index[hash] = previous = new BeaconChannelSummary(hash, count, first, last);
                batch?.Add(previous);
            }
            ct.ThrowIfCancellationRequested();
            if (batch is { Count: > 0 } && Volatile.Read(ref _indexGeneration) == generation)
                ChannelPageReady?.Invoke(batch.AsReadOnly());
        }
        ct.ThrowIfCancellationRequested();
    }

    public Task<IReadOnlyDictionary<string, BeaconObserverLocation>> GetObserverLocationsAsync(CancellationToken ct = default)
        => GetObserverLocationsAsync([Region], ct);

    /// <summary>Observer positions come from the matching advertised node, never from a name or partial key.
    /// Results can be partial when no position was advertised or the three-page lookup limit was reached.</summary>
    public async Task<IReadOnlyDictionary<string, BeaconObserverLocation>> GetObserverLocationsAsync(
        IEnumerable<string> iatas, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        const int areasPerRequest = 8;
        const int pageLimit = 3;
        var areas = iatas.Where(a => a is { Length: 3 } && a.All(char.IsAsciiLetter))
            .Select(a => a.ToUpperInvariant()).Distinct().Take(areasPerRequest * pageLimit).Order(StringComparer.Ordinal).ToArray();
        if (areas.Length == 0) return new Dictionary<string, BeaconObserverLocation>(StringComparer.OrdinalIgnoreCase);
        var keyAreas = string.Join(',', areas);
        // Adjacent messages commonly alternate between a few overlapping sets of areas.
        // Keep hits independent of any slower network lookup in progress.
        ObserverSnapshot? Cached() => _observers.FirstOrDefault(s =>
            s.Areas == keyAreas && Environment.TickCount64 - s.LoadedAt < 120_000);
        if (Cached() is { } hit) return hit.Locations;

        await _observerFetch.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Cached() is { } prior) return prior.Locations;
            var locations = new Dictionary<string, BeaconObserverLocation>(StringComparer.OrdinalIgnoreCase);
            // Reserve a page for every subsequent batch, never increasing the network budget.
            var pages = pageLimit - (areas.Length - 1) / areasPerRequest;
            foreach (var batch in areas.Chunk(areasPerRequest))
            {
                var route = $"nodes?iatas={string.Join(',', batch)}&limit=1000&sort=lastSeen&order=desc";
                await foreach (var row in ReadPagesAsync<ObserverNode>(route, pages, ct).ConfigureAwait(false))
                {
                    if (!row.IsObserver || !Guid.TryParseExact(row.ObserverId, "D", out var id) || id == Guid.Empty ||
                        !ValidPosition(row.Lat, row.Lng)) continue;
                    var key = id.ToString("D");
                    locations.TryAdd(key, new BeaconObserverLocation(key, row.Lat!.Value, row.Lng!.Value));
                }
                pages = 1;
            }
            ct.ThrowIfCancellationRequested();
            if (locations.Count == 0) return locations;
            var snapshot = new ObserverSnapshot(keyAreas, Environment.TickCount64, locations.AsReadOnly());
            _observers = [.. _observers.TakeLast(3), snapshot];
            return snapshot.Locations;
        }
        finally
        {
            _observerFetch.Release();
        }
    }

    private static bool ValidPosition(double? lat, double? lon) =>
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180 && (lat != 0 || lon != 0);

    private async IAsyncEnumerable<T> ReadPagesAsync<T>(string route, int maxPages,
        [EnumeratorCancellation] CancellationToken ct) where T : class
    {
        await foreach (var (items, _) in ReadBatchesAsync<T>(route, maxPages, ct).ConfigureAwait(false))
            foreach (var item in items)
                if (item is not null) yield return item;
    }

    private async IAsyncEnumerable<(T?[] Items, bool More)> ReadBatchesAsync<T>(string route, int maxPages,
        [EnumeratorCancellation] CancellationToken ct) where T : class
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursor = "";
        for (var n = 0; n < maxPages; n++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await GetAsync<Page<T>>(route + cursor, ct).ConfigureAwait(false);
            if (page?.Items is null) throw new BeaconException("Beacon did not return a list.");
            // Opaque page cursors keep entries with the same millisecond timestamp distinct.
            if (page.NextPageCursor is { Length: > 0 and <= 512 } token)
                cursor = "&pageCursor=" + Uri.EscapeDataString(token);
            else if (page.NextCursor is > 0)
                cursor = $"&cursor={page.NextCursor}";
            else cursor = "";
            var more = n + 1 < maxPages && page.HasMore && page.Items.Length > 0 &&
                cursor.Length > 0 && seen.Add(cursor);
            yield return (page.Items, more);
            if (!more) yield break;
        }
    }

    private sealed record PacketSummary(string? PacketHash, int PayloadType, int ObservationCount,
        long FirstHeardAt, long LastHeardAt);
    private sealed record ObserverNode(string? ObserverId, bool IsObserver, double? Lat, double? Lng);
}
