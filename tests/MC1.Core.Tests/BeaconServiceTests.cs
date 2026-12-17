using System.Net;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public class BeaconServiceTests
{
    private const string Id = "11111111-2222-3333-4444-555555555555";
    private const string Hash = "0123456789ABCDEF";
    private static readonly string Key = new('B', 64);
    private static readonly string OtherKey = Key[..62] + "AD";

    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Routes { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.StartsWith("https://live.meshcore.ca/api/v1/", request.RequestUri!.AbsoluteUri);
            Routes.Add(request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static object Node(string key, int type = 2) => new
    {
        id = Id, publicKey = key.ToLowerInvariant(), name = "Repeater", nodeType = type,
        knownNeighborCount = 6, lastSeen = 2000, defaultScope = "#ykf",
        iatas = new[] { new { iata = "ABC", lastHeard = 2000 }, new { iata = "YKF", lastHeard = 1000 } }
    };

    [Fact]
    public async Task ExactKeyWinsOverMatchingNameAndPrefixAndKeepsLocalAreaTimeSeparate()
    {
        var handler = new Handler(JsonSerializer.Serialize(new { items = new[] { Node(OtherKey), Node(Key) } }));
        using var http = new HttpClient(handler);
        var service = new BeaconService("YKF", http);
        var node = await service.GetNodeAsync(Key);
        Assert.NotNull(node);
        Assert.Equal(Key, node.PublicKey);
        Assert.Equal(2000, node.LastSeen.ToUnixTimeMilliseconds());
        Assert.Equal(1000, node.RegionLastHeard!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(6, node.KnownNeighborCount);
        Assert.EndsWith("/nodes?pubkey=" + Key.ToLowerInvariant(), Assert.Single(handler.Routes));
        Assert.Null(await service.GetNodeAsync(new string('C', 64)));
    }

    [Fact]
    public async Task RecentRepeatersAreFilteredAndDeduplicatedWithoutSendingContactKeys()
    {
        var handler = new Handler(JsonSerializer.Serialize(new { items = new[] { Node(Key), Node(OtherKey, 1), Node(Key) } }));
        using var http = new HttpClient(handler);
        Assert.Equal(Key, Assert.Single(await new BeaconService("YKF", http).GetRepeatersAsync()).PublicKey);
        var route = Assert.Single(handler.Routes);
        Assert.Contains("iata=YKF", route);
        Assert.Contains("type=2", route);
        Assert.DoesNotContain("pubkey", route);
    }

    [Fact]
    public async Task InvalidIdentifiersNeverLeaveTheClient()
    {
        var handler = new Handler("{}");
        using var http = new HttpClient(handler);
        var service = new BeaconService("YKF", http);
        await Assert.ThrowsAsync<BeaconException>(() => service.GetNodeAsync(Key[..8]));
        await Assert.ThrowsAsync<BeaconException>(() => service.GetAdvertsAsync("../packets"));
        await Assert.ThrowsAsync<BeaconException>(() => service.GetPacketAsync(Hash[..15] + "G", Key));
        await Assert.ThrowsAsync<BeaconException>(() => service.GetPacketAsync(Hash, new string('!', 64)));
        Assert.Empty(handler.Routes);
    }

    [Fact]
    public async Task AdvertHistoryUsesOriginatingObservationsAndKeepsOneLatestHearingPerHash()
    {
        var handler = new Handler("""
            {"items":[
                {"packetHash":"0123456789abcdef","payloadType":4,"heardAt":100},
                {"packetHash":"aaaaaaaaaaaaaaaa","payloadType":4,"heardAt":200},
                {"packetHash":"0123456789ABCDEF","payloadType":4,"heardAt":300},
                {"packetHash":"bbbbbbbbbbbbbbbb","payloadType":5,"heardAt":400},
                {"packetHash":"bad","payloadType":4,"heardAt":500}
            ]}
            """);
        using var http = new HttpClient(handler);
        var history = await new BeaconService("YKF", http).GetAdvertsAsync(Id);
        Assert.Contains($"/nodes/{Id}/observations?", Assert.Single(handler.Routes));
        Assert.Equal(new[] { Hash, "AAAAAAAAAAAAAAAA" }, history.Select(a => a.PacketHash));
        Assert.Equal(300, history[0].HeardAt.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task PacketKeepsDistinctReceiversAndWidthsButDropsBrokerDuplicatesAndInvalidPaths()
    {
        var handler = new Handler(JsonSerializer.Serialize(new
        {
            packetHash = Hash.ToLowerInvariant(), header = new { payloadType = 4 }, originPubkey = Key.ToLowerInvariant(),
            observations = new object[]
            {
                new { observerId = "r1", sourceBroker = "B", heardAt = 130, pathLength = new { hashSize = 3, hopCount = 1 }, pathBytes = "aabbcc" },
                new { observerId = "r1", sourceBroker = "A", observerName = "North", iata = "YKF", heardAt = 100,
                    rssi = -97, snr = 2.5, pathLength = new { hashSize = 3, hopCount = 1 }, pathBytes = "AABBCC",
                    resolvedPath = new[] { new { confidence = "high", nodes = new[] { new { name = "Hill", publicKey = "aabbcc" } } } } },
                new { observerId = "r1", heardAt = 110, pathLength = new { hashSize = 1, hopCount = 3 }, pathBytes = "aabbcc",
                    resolvedPath = new[] { new { confidence = "ambiguous", nodes = new[] { new { name = "West" }, new { name = "East" } } } } },
                new { observerId = "r1", heardAt = 120, pathLength = new { hashSize = 2, hopCount = 2 }, pathBytes = "ffaa1234" },
                new { observerId = "r2", heardAt = 140, pathLength = new { hashSize = 3, hopCount = 1 }, pathBytes = "aabbcc" },
                new { observerId = "r2", heardAt = 150, pathLength = new { hashSize = 3, hopCount = 0 } },
                new { observerId = "r2", heardAt = 160, pathLength = new { hashSize = 3, hopCount = 2 }, pathBytes = "aa" }
            }
        }));
        using var http = new HttpClient(handler);
        var packet = await new BeaconService("YKF", http).GetPacketAsync(Hash, Key);
        Assert.NotNull(packet);
        var rows = packet.Receptions;
        Assert.Equal(5, rows.Count);
        Assert.Equal("Hill", Assert.Single(rows[0].Hops).Label);
        Assert.Equal(100, rows[0].HeardAt.ToUnixTimeMilliseconds());
        Assert.Equal(-97d, rows[0].Rssi);
        Assert.Equal(2.5, rows[0].Snr);
        Assert.Equal(new[] { "AA", "BB", "CC" }, rows[1].Hops.Select(h => h.Hash));
        Assert.Equal("ambiguous", rows[1].Hops[0].Confidence);
        Assert.Contains("West", rows[1].Hops[0].Label);
        Assert.Contains("East", rows[1].Hops[0].Label);
        Assert.Equal("none", rows[1].Hops[1].Confidence);
        Assert.Equal(new[] { "FFAA", "1234" }, rows[2].Hops.Select(h => h.Hash));
        Assert.Equal("r2", rows[3].ObserverId);
        Assert.Empty(rows[4].Hops);
    }

    [Theory]
    [InlineData("0123456789abcdef", 4, false)]
    [InlineData("1123456789abcdef", 4, true)]
    [InlineData("0123456789abcdef", 5, true)]
    public async Task WrongOriginHashOrTypeCannotBeAttributedToContact(string packetHash, int payloadType, bool sameKey)
    {
        using var http = new HttpClient(new Handler(JsonSerializer.Serialize(new
        {
            packetHash, header = new { payloadType }, originPubkey = sameKey ? Key : OtherKey, observations = Array.Empty<object>()
        })));
        Assert.Null(await new BeaconService("YKF", http).GetPacketAsync(Hash, Key));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task MalformedOrUnavailableResponseIsSafeForDisplay(HttpStatusCode status)
    {
        using var http = new HttpClient(new Handler("sensitive-response-text", status));
        var error = await Assert.ThrowsAsync<BeaconException>(() => new BeaconService("YKF", http).GetNodeAsync(Key));
        Assert.DoesNotContain("sensitive-response-text", error.Message);
        Assert.DoesNotContain(Key, error.Message);
    }

    [Fact]
    public async Task MissingPacketAndCallerCancellationAreDifferentOutcomes()
    {
        using var http = new HttpClient(new Handler("missing", HttpStatusCode.NotFound));
        var service = new BeaconService("YKF", http);
        Assert.Null(await service.GetPacketAsync(Hash, Key));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetPacketAsync(Hash, Key, new CancellationToken(canceled: true)));
    }
}
