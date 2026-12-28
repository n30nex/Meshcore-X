using System.Net;
using System.Text.Json;

namespace MC1.Core.Services;

public sealed record BeaconNode(string Id, string PublicKey, string Name, DateTimeOffset LastSeen,
    DateTimeOffset? RegionLastHeard, int KnownNeighborCount, string? Scope, bool Stale)
{
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public IReadOnlyList<BeaconHearing> HeardIn { get; init; } = [];

    // A direct lookup and a directory row can describe the same snapshot in separate arrays.
    public bool Equals(BeaconNode? other) => ReferenceEquals(this, other) || other is not null &&
        Id == other.Id && PublicKey == other.PublicKey && Name == other.Name && LastSeen == other.LastSeen &&
        RegionLastHeard == other.RegionLastHeard && KnownNeighborCount == other.KnownNeighborCount &&
        Scope == other.Scope && Stale == other.Stale && Latitude == other.Latitude && Longitude == other.Longitude &&
        HeardIn.SequenceEqual(other.HeardIn);

    public override int GetHashCode() => HashCode.Combine(Id, PublicKey, LastSeen, RegionLastHeard);
}
public sealed record BeaconHearing(string Iata, DateTimeOffset At);
public sealed record BeaconAdvert(string PacketHash, DateTimeOffset HeardAt);
public sealed record BeaconPacket(string PacketHash, string PublicKey, IReadOnlyList<BeaconReception> Receptions);
public sealed record BeaconReception(string ObserverId, string ObserverName, string Iata, DateTimeOffset HeardAt,
    double? Rssi, double? Snr, int HashSize, string PathHex, IReadOnlyList<BeaconHop> Hops);
public sealed record BeaconHop(string Hash, string Label, string Confidence,
    string? PublicKey = null, double? Latitude = null, double? Longitude = null);
public sealed record BeaconObserverLocation(string ObserverId, double Latitude, double Longitude);
public sealed record BeaconChannelSummary(string PacketHash, int ObserverCount,
    DateTimeOffset FirstHeard, DateTimeOffset LastHeard);
public sealed class BeaconException(string message) : Exception(message) { }
public sealed record BeaconStatus(DateTimeOffset CheckedAt, DateTimeOffset? LastSuccess, bool Available);

/// <summary>Read-only Beacon lookups. Only public identifiers go on the wire. No message bodies are mapped.</summary>
public sealed partial class BeaconService(string? region = null, HttpClient? http = null)
{
    private const string Api = "https://live.meshcore.ca/api/v1/";
    public string Region { get; } = BeaconRegion.NormalizeCode(region);
    private const int AdvertType = 4;
    private const int ChannelTextType = 5;
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    });

    public async Task<BeaconNode?> GetNodeAsync(string publicKey, CancellationToken ct = default)
    {
        ValidateKey(publicKey);
        var nodes = await GetAsync<Page<Node>>($"nodes?pubkey={publicKey.ToLowerInvariant()}", ct).ConfigureAwait(false);
        return nodes?.Items?.FirstOrDefault(n => n is not null &&
            publicKey.Equals(n.PublicKey, StringComparison.OrdinalIgnoreCase))?.ToModel(Region);
    }

    public Task<IReadOnlyList<BeaconNode>> GetRepeatersAsync(CancellationToken ct = default) =>
        ReadRepeatersAsync(50, 1, ct);

    /// <summary>Bounded regional snapshot. Unlocated repeaters remain available for inspection.</summary>
    public Task<IReadOnlyList<BeaconNode>> GetRegionalRepeatersAsync(CancellationToken ct = default) =>
        ReadRepeatersAsync(200, 4, ct);

    private async Task<IReadOnlyList<BeaconNode>> ReadRepeatersAsync(int limit, int pages, CancellationToken ct)
    {
        var rows = new List<BeaconNode>();
        var route = $"nodes?iata={Region}&type=2&limit={limit}&sort=lastSeen&order=desc";
        await foreach (var row in ReadPagesAsync<Node>(route, pages, ct).ConfigureAwait(false))
            if (row.NodeType == 2 && row.ToModel(Region) is { RegionLastHeard: not null } node)
                rows.Add(node);
        ct.ThrowIfCancellationRequested();
        return rows.OrderByDescending(n => n.RegionLastHeard)
            .DistinctBy(n => n.PublicKey).Take(limit * pages).ToArray();
    }

    public async Task<IReadOnlyList<BeaconAdvert>> GetAdvertsAsync(string nodeId, CancellationToken ct = default)
    {
        if (!Guid.TryParseExact(nodeId, "D", out var id)) throw new BeaconException("Invalid Beacon node ID.");
        // Node observations are of packets originated by this node, including copies at different observers.
        var page = await GetAsync<Page<Observation>>($"nodes/{id:D}/observations?limit=200", ct).ConfigureAwait(false);
        return (page?.Items ?? []).OfType<Observation>()
            .Where(o => o.PayloadType == AdvertType && Hex(o.PacketHash, 16) && ValidTime(o.HeardAt))
            .OrderByDescending(o => o.HeardAt).DistinctBy(o => o.PacketHash, StringComparer.OrdinalIgnoreCase)
            .Take(10).Select(o => new BeaconAdvert(o.PacketHash!.ToUpperInvariant(), TimeOf(o.HeardAt))).ToArray();
    }

    public async Task<BeaconPacket?> GetPacketAsync(string packetHash, string expectedPublicKey, CancellationToken ct = default)
    {
        ValidateKey(expectedPublicKey);
        var packet = await ReadPacketAsync(packetHash, AdvertType, ct).ConfigureAwait(false);
        if (packet is null || !expectedPublicKey.Equals(packet.OriginPubkey, StringComparison.OrdinalIgnoreCase)) return null;
        return ToPacket(packet, packetHash, expectedPublicKey);
    }

    private readonly InFlight<(string Hash, byte Channel), BeaconPacket?> _packetReads = new();

    /// <summary>Matches a captured group text packet, which has no authenticated sender public key.</summary>
    public async Task<BeaconPacket?> GetChannelPacketAsync(string hash, byte channelHash, CancellationToken ct = default)
    {
        if (!Hex(hash, 16)) throw new BeaconException("Invalid Beacon packet hash.");
        var canonical = hash.ToUpperInvariant();
        return await _packetReads.ReadAsync((canonical, channelHash), token => FetchChannelPacketAsync(canonical, channelHash, token), ct)
            .ConfigureAwait(false);
    }

    private async Task<BeaconPacket?> FetchChannelPacketAsync(string hash, byte channelHash, CancellationToken ct)
    {
        var packet = await ReadPacketAsync(hash, ChannelTextType, ct).ConfigureAwait(false);
        if (packet is null || !string.Equals(packet.ChannelHash, channelHash.ToString("X2"), StringComparison.OrdinalIgnoreCase))
            return null;
        return ToPacket(packet, hash, string.Empty);
    }

    private async Task<Packet?> ReadPacketAsync(string hash, int payloadType, CancellationToken ct)
    {
        if (!Hex(hash, 16)) throw new BeaconException("Invalid Beacon packet hash.");
        var packet = await GetAsync<Packet>($"packets/{hash.ToLowerInvariant()}", ct).ConfigureAwait(false);
        return packet?.Header?.PayloadType == payloadType && hash.Equals(packet.PacketHash, StringComparison.OrdinalIgnoreCase)
            ? packet : null;
    }

    private static BeaconPacket ToPacket(Packet packet, string packetHash, string publicKey)
    {
        // A receiver can report through several brokers. Keep its first hearing of each distinct path.
        var receptions = (packet.Observations ?? []).OfType<Reception>()
            .Select(r => r.ToModel()).OfType<BeaconReception>().OrderBy(r => r.HeardAt)
            .DistinctBy(r => (r.ObserverId, r.HashSize, r.PathHex)).ToArray();
        return new BeaconPacket(packetHash.ToUpperInvariant(), publicKey.ToUpperInvariant(), receptions);
    }

    // Observe real requests only. No health-check traffic, query strings, or packet identifiers.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BeaconStatus> Health = new();
    public static BeaconStatus? StatusFor(string? region) => Health.GetValueOrDefault(BeaconRegion.NormalizeCode(region));

    private async Task<T?> GetAsync<T>(string route, CancellationToken ct) where T : class
    {
        try
        {
            var result = await RequestAsync<T>(route, ct).ConfigureAwait(false);
            // A 404 is a successful lookup with no corresponding record.
            if (!ct.IsCancellationRequested) RecordStatus(true);
            return result;
        }
        catch (BeaconException) when (!ct.IsCancellationRequested)
        {
            RecordStatus(false);
            throw;
        }
    }

    private void RecordStatus(bool available)
    {
        if (Region.Length == 0 || http is not null) return;
        var now = DateTimeOffset.UtcNow;
        Health.AddOrUpdate(Region, new BeaconStatus(now, available ? now : null, available),
            (_, previous) => new(now, available ? now : previous.LastSuccess, available));
    }

    private async Task<T?> RequestAsync<T>(string route, CancellationToken ct) where T : class
    {
        // Do not accidentally request a global feed or contact details before region setup.
        if (Region.Length == 0 && route != "iatas")
            throw new BeaconException("Choose a Canadian Beacon region first.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        try
        {
            using var response = await (http ?? Shared).GetAsync(Api + route, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new BeaconException("Beacon is busy. Try again in a minute.");
            if (!response.IsSuccessStatusCode)
                throw new BeaconException($"Beacon is unavailable (HTTP {(int)response.StatusCode}).");
            const int maxBytes = 2 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > maxBytes) throw new IOException("Response too large.");
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var body = new BoundedJson(stream, maxBytes);
            return await JsonSerializer.DeserializeAsync<T>(body, JsonSerializerOptions.Web, token).ConfigureAwait(false)
                ?? throw new JsonException();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BeaconException("Beacon took too long to respond.");
        }
        catch (JsonException) { throw new BeaconException("Beacon returned an unreadable response."); }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            throw new BeaconException("Could not read from Beacon. Check your connection and try again.");
        }
    }

    private static void ValidateKey(string key)
    {
        if (!Hex(key, 64)) throw new BeaconException("A full 32-byte public key is required.");
    }

    private static bool Hex(string? text, int length) => text?.Length == length && text.All(char.IsAsciiHexDigit);
    private static bool ValidTime(long ms) => ms is > 0 and <= 253402300799999L;
    private static DateTimeOffset TimeOf(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms);
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null :
        new string(value.Trim().Where(c => !char.IsControl(c)).Take(80).ToArray());

    // Deliberately narrow projections of the public API. Raw and parsed packet payloads are skipped.
    private sealed record Page<T>(T?[]? Items, bool HasMore, string? NextPageCursor, long? NextCursor) where T : class;
    private sealed record Area(string? Iata, long LastHeard);
    private sealed record Node(string? Id, string? PublicKey, string? Name, int NodeType, long LastSeen,
        Area?[]? Iatas, int KnownNeighborCount, string? DefaultScope, bool Stale, double? Lat, double? Lng)
    {
        public BeaconNode? ToModel(string region)
        {
            if (!Guid.TryParseExact(Id, "D", out var id) || !Hex(PublicKey, 64) || !ValidTime(LastSeen)) return null;
            var key = PublicKey!.ToUpperInvariant();
            var hearings = (Iatas ?? []).OfType<Area>().Where(a => ValidTime(a.LastHeard))
                .Select(a => new BeaconHearing(BeaconRegion.NormalizeCode(a.Iata), TimeOf(a.LastHeard)))
                .Where(a => a.Iata.Length > 0).OrderByDescending(a => a.At).DistinctBy(a => a.Iata).ToArray();
            var located = ValidPosition(Lat, Lng);
            return new BeaconNode(id.ToString("D"), key, Clean(Name) ?? key[..12], TimeOf(LastSeen),
                hearings.FirstOrDefault(a => a.Iata == region)?.At, Math.Max(0, KnownNeighborCount), Clean(DefaultScope), Stale)
            {
                Latitude = located ? Lat : null,
                Longitude = located ? Lng : null,
                HeardIn = hearings
            };
        }
    }

    private sealed record Observation(string? PacketHash, int PayloadType, long HeardAt);
    private sealed record Header(int PayloadType);
    private sealed record Packet(string? PacketHash, string? OriginPubkey, string? ChannelHash,
        Header? Header, Reception?[]? Observations);
    private sealed record PathLength(int HashSize, int HopCount);
    private sealed record Reception(string? ObserverId, string? ObserverName, string? Iata, long HeardAt,
        double? Rssi, double? Snr, PathLength? PathLength, string? PathBytes, ResolvedHop?[]? ResolvedPath)
    {
        public BeaconReception? ToModel()
        {
            if (string.IsNullOrWhiteSpace(ObserverId) || !ValidTime(HeardAt) ||
                PathLength is not { HashSize: >= 1 and <= 3, HopCount: >= 0 and <= 63 } path) return null;
            var width = 2 * path.HashSize;
            var bytes = PathBytes ?? "";
            if (!Hex(bytes, path.HopCount * width)) return null;
            bytes = bytes.ToUpperInvariant();
            var hops = new BeaconHop[path.HopCount];
            for (int i = 0; i < hops.Length; i++)
            {
                var hash = bytes.Substring(i * width, width);
                hops[i] = Resolve(hash, ResolvedPath?.ElementAtOrDefault(i));
            }
            return new BeaconReception(ObserverId.ToLowerInvariant(), Clean(ObserverName) ?? "Unnamed observer",
                Clean(Iata) ?? "", TimeOf(HeardAt), Rssi, Snr, path.HashSize, bytes, hops);
        }
    }

    private sealed record ResolvedHop(string? Confidence, Candidate?[]? Nodes);
    private sealed record Candidate(string? Name, string? PublicKey, double? Latitude, double? Longitude);

    private static BeaconHop Resolve(string hash, ResolvedHop? hop)
    {
        static string Label(Candidate n, string fallback) =>
            Clean(n.Name) ?? n.PublicKey?[..Math.Min(n.PublicKey.Length, 12)] ?? fallback;

        var candidates = (hop?.Nodes ?? []).OfType<Candidate>()
            .Where(n => n.PublicKey is null || n.PublicKey.StartsWith(hash, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        // Never turn a prefix, or one remaining candidate from an ambiguous result, into a clickable identity.
        if (hop?.Confidence == "high" && hop.Nodes?.Length == 1 && candidates.Length == 1)
        {
            var node = candidates[0];
            var key = Hex(node.PublicKey, 64) ? node.PublicKey!.ToUpperInvariant() : null;
            var located = key is not null && ValidPosition(node.Latitude, node.Longitude);
            return new BeaconHop(hash, Label(node, hash), "high", key,
                located ? node.Latitude : null, located ? node.Longitude : null);
        }
        if (hop?.Confidence == "ambiguous" || candidates.Length > 1)
        {
            var names = string.Join(" / ", candidates.Take(3).Select(n => Label(n, hash)));
            if (candidates.Length > 3) names += $" +{candidates.Length - 3}";
            return new BeaconHop(hash, names.Length == 0 ? "Ambiguous" : $"Ambiguous · {names}", "ambiguous");
        }
        return new BeaconHop(hash, "Unknown", "none");
    }
}
