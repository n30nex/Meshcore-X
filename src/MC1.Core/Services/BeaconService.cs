using System.Net;
using System.Text.Json;

namespace MC1.Core.Services;

public sealed record BeaconNode(string Id, string PublicKey, string Name, DateTimeOffset LastSeen,
    DateTimeOffset? YkfLastHeard, int KnownNeighborCount, string? Scope, bool Stale);
public sealed record BeaconAdvert(string PacketHash, DateTimeOffset HeardAt);
public sealed record BeaconPacket(string PacketHash, string PublicKey, IReadOnlyList<BeaconReception> Receptions);
public sealed record BeaconReception(string ObserverId, string ObserverName, string Iata, DateTimeOffset HeardAt,
    double? Rssi, double? Snr, int HashSize, string PathHex, IReadOnlyList<BeaconHop> Hops);
public sealed record BeaconHop(string Hash, string Label, string Confidence);
public sealed class BeaconException(string message) : Exception(message) { }

/// <summary>Read-only Beacon lookups. Only public identifiers go on the wire. No message bodies are mapped.</summary>
public sealed class BeaconService(HttpClient? http = null)
{
    private const string Api = "https://canadaverse.org/beacon-dev/api/v1/";
    private const int AdvertType = 4;
    private static readonly HttpClient Shared = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All
    });

    public async Task<BeaconNode?> GetNodeAsync(string publicKey, CancellationToken ct = default)
    {
        ValidateKey(publicKey);
        var nodes = await GetAsync<Page<Node>>($"nodes?pubkey={publicKey.ToLowerInvariant()}", ct).ConfigureAwait(false);
        return nodes?.Items?.FirstOrDefault(n => n is not null &&
            publicKey.Equals(n.PublicKey, StringComparison.OrdinalIgnoreCase))?.ToModel();
    }

    public async Task<IReadOnlyList<BeaconNode>> GetRepeatersAsync(CancellationToken ct = default)
    {
        var nodes = await GetAsync<Page<Node>>("nodes?iata=YKF&type=2&limit=50&sort=lastSeen&order=desc", ct)
            .ConfigureAwait(false);
        return (nodes?.Items ?? []).OfType<Node>().Where(n => n.NodeType == 2)
            .Select(n => n.ToModel()).OfType<BeaconNode>().OrderByDescending(n => n.YkfLastHeard)
            .DistinctBy(n => n.PublicKey).Take(50).ToArray();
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
        if (!Hex(packetHash, 16)) throw new BeaconException("Invalid Beacon packet hash.");
        var packet = await GetAsync<Packet>($"packets/{packetHash.ToLowerInvariant()}", ct).ConfigureAwait(false);
        if (packet?.Header?.PayloadType != AdvertType ||
            !packetHash.Equals(packet.PacketHash, StringComparison.OrdinalIgnoreCase) ||
            !expectedPublicKey.Equals(packet.OriginPubkey, StringComparison.OrdinalIgnoreCase)) return null;

        // A receiver can report through several brokers. Keep its first hearing of each distinct path.
        var receptions = (packet.Observations ?? []).OfType<Reception>()
            .Select(r => r.ToModel()).OfType<BeaconReception>().OrderBy(r => r.HeardAt)
            .DistinctBy(r => (r.ObserverId, r.HashSize, r.PathHex)).ToArray();
        return new BeaconPacket(packetHash.ToUpperInvariant(), expectedPublicKey.ToUpperInvariant(), receptions);
    }

    private async Task<T?> GetAsync<T>(string route, CancellationToken ct) where T : class
    {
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
            await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, token).ConfigureAwait(false);
            using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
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
    private sealed record Page<T>(T?[]? Items) where T : class;
    private sealed record Area(string? Iata, long LastHeard);
    private sealed record Node(string? Id, string? PublicKey, string? Name, int NodeType, long LastSeen,
        Area?[]? Iatas, int KnownNeighborCount, string? DefaultScope, bool Stale)
    {
        public BeaconNode? ToModel()
        {
            if (!Guid.TryParseExact(Id, "D", out var id) || !Hex(PublicKey, 64) || !ValidTime(LastSeen)) return null;
            var key = PublicKey!.ToUpperInvariant();
            var local = (Iatas ?? []).OfType<Area>()
                .Where(a => string.Equals(a.Iata, "YKF", StringComparison.OrdinalIgnoreCase) && ValidTime(a.LastHeard))
                .Select(a => (DateTimeOffset?)TimeOf(a.LastHeard)).Max();
            return new BeaconNode(id.ToString("D"), key, Clean(Name) ?? key[..12], TimeOf(LastSeen),
                local, KnownNeighborCount, Clean(DefaultScope), Stale);
        }
    }

    private sealed record Observation(string? PacketHash, int PayloadType, long HeardAt);
    private sealed record Header(int PayloadType);
    private sealed record Packet(string? PacketHash, string? OriginPubkey, Header? Header, Reception?[]? Observations);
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
    private sealed record Candidate(string? Name, string? PublicKey);

    private static BeaconHop Resolve(string hash, ResolvedHop? hop)
    {
        var candidates = (hop?.Nodes ?? []).OfType<Candidate>()
            .Where(n => n.PublicKey is null || n.PublicKey.StartsWith(hash, StringComparison.OrdinalIgnoreCase))
            .Select(n => Clean(n.Name) ?? n.PublicKey?[..Math.Min(n.PublicKey.Length, 12)] ?? hash).ToArray();
        if (hop?.Confidence == "high" && candidates.Length == 1)
            return new BeaconHop(hash, candidates[0], "high");
        if (hop?.Confidence == "ambiguous" || candidates.Length > 1)
        {
            var names = string.Join(" / ", candidates.Take(3));
            if (candidates.Length > 3) names += $" +{candidates.Length - 3}";
            return new BeaconHop(hash, names.Length == 0 ? "Ambiguous" : $"Ambiguous · {names}", "ambiguous");
        }
        return new BeaconHop(hash, "Unknown", "none");
    }
}
