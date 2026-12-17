using System.Runtime.CompilerServices;

namespace MC1.Core.Services;

public sealed partial class BeaconService
{
    // One service belongs to one region. Only retain public packet summaries, never local messages.
    private sealed record Snapshot(DateTimeOffset CheckedAt, IReadOnlyDictionary<string, BeaconChannelSummary> Packets);
    private volatile Snapshot? _snapshot;
    private sealed record ObserverSnapshot(string Areas, long LoadedAt, IReadOnlyDictionary<string, BeaconObserverLocation> Locations);
    private volatile ObserverSnapshot? _observers;

    /// <summary>
    /// Recent channel-text packets reported in the selected region. Counts and times are network-wide.
    /// A miss in this bounded sample says nothing about whether the message was delivered.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, BeaconChannelSummary>> GetChannelIndexAsync(
        CancellationToken ct = default, bool incremental = false)
    {
        ct.ThrowIfCancellationRequested();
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
        var route = $"packets?iata={Region}&payloadType={ChannelTextType}&limit=200&since={since}&until={until}";
        await foreach (var row in ReadPagesAsync<PacketSummary>(route, 8, ct).ConfigureAwait(false))
        {
            if (row.PayloadType != ChannelTextType || !Hex(row.PacketHash, 16) || row.ObservationCount < 1 ||
                row.FirstHeardAt < since || row.FirstHeardAt > until || !ValidTime(row.LastHeardAt)) continue;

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
            index[hash] = new BeaconChannelSummary(hash, count, first, last);
        }
        ct.ThrowIfCancellationRequested();
        if (index.Count > 1600)
            index = index.Values.OrderByDescending(p => p.FirstHeard).Take(1600)
                .ToDictionary(p => p.PacketHash, StringComparer.OrdinalIgnoreCase);
        _snapshot = new(now, index);
        return index;
    }

    public Task<IReadOnlyDictionary<string, BeaconObserverLocation>> GetObserverLocationsAsync(CancellationToken ct = default)
        => GetObserverLocationsAsync([Region], ct);

    /// <summary>Observer positions come from the matching advertised node, never from a name or partial key.</summary>
    public async Task<IReadOnlyDictionary<string, BeaconObserverLocation>> GetObserverLocationsAsync(
        IEnumerable<string> iatas, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var areas = iatas.Where(a => a is { Length: 3 } && a.All(char.IsAsciiLetter))
            .Select(a => a.ToUpperInvariant()).Distinct().Take(8).Order(StringComparer.Ordinal).ToArray();
        var keyAreas = string.Join(',', areas);
        // Opening several packets in a conversation often requests the same
        // directory. Keep just one successful set per regional service in memory.
        if (_observers is { } prior && prior.Areas == keyAreas &&
            Environment.TickCount64 - prior.LoadedAt < 120_000)
            return prior.Locations;
        var locations = new Dictionary<string, BeaconObserverLocation>(StringComparer.OrdinalIgnoreCase);
        if (areas.Length == 0) return locations;

        // The observer directory lacks coordinates. Batch node summaries for the requested areas
        // instead of doing a separate pair of observer and node requests for every receiver.
        var route = $"nodes?iatas={keyAreas}&limit=1000&sort=lastSeen&order=desc";
        await foreach (var row in ReadPagesAsync<ObserverNode>(route, 3, ct).ConfigureAwait(false))
        {
            if (!row.IsObserver || !Guid.TryParseExact(row.ObserverId, "D", out var id) || id == Guid.Empty ||
                !ValidPosition(row.Lat, row.Lng)) continue;
            var key = id.ToString("D");
            locations.TryAdd(key, new BeaconObserverLocation(key, row.Lat!.Value, row.Lng!.Value));
        }
        ct.ThrowIfCancellationRequested();
        if (locations.Count == 0) return locations;
        var snapshot = new ObserverSnapshot(keyAreas, Environment.TickCount64, locations.AsReadOnly());
        _observers = snapshot;
        return snapshot.Locations;
    }

    private static bool ValidPosition(double? lat, double? lon) =>
        lat is >= -90 and <= 90 && lon is >= -180 and <= 180 && (lat != 0 || lon != 0);

    private async IAsyncEnumerable<T> ReadPagesAsync<T>(string route, int maxPages,
        [EnumeratorCancellation] CancellationToken ct) where T : class
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursor = "";
        for (var n = 0; n < maxPages; n++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await GetAsync<Page<T>>(route + cursor, ct).ConfigureAwait(false);
            if (page?.Items is null) throw new BeaconException("Beacon did not return a list.");
            foreach (var item in page.Items)
                if (item is not null) yield return item;
            if (!page.HasMore || page.Items.Length == 0) yield break;
            // Opaque page cursors keep entries with the same millisecond timestamp distinct.
            if (page.NextPageCursor is { Length: > 0 and <= 512 } token)
                cursor = "&pageCursor=" + Uri.EscapeDataString(token);
            else if (page.NextCursor is > 0)
                cursor = $"&cursor={page.NextCursor}";
            else yield break;
            if (!seen.Add(cursor)) yield break;
        }
    }

    private sealed record PacketSummary(string? PacketHash, int PayloadType, int ObservationCount,
        long FirstHeardAt, long LastHeardAt);
    private sealed record ObserverNode(string? ObserverId, bool IsObserver, double? Lat, double? Lng);
}
