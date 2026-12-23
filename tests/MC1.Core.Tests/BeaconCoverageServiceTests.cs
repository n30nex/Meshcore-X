using System.Net;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public class BeaconCoverageServiceTests
{
    private const string Hash = "ABCDEF1256789012";
    private const string Id = "aaaaaaaa-1111-2222-3333-444444444444";
    private static readonly string Key = "abcdef" + new string('0', 58);

    private sealed class Handler(params object[] pages) : HttpMessageHandler
    {
        public List<string> Routes { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.StartsWith("https://live.meshcore.ca/api/v1/", request.RequestUri!.AbsoluteUri);
            var page = pages[Routes.Count];
            Routes.Add(request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(page))
            });
        }
    }

    [Fact]
    public async Task GroupTextUsesHashAndChannelWithoutSenderOrBody()
    {
        var handler = new Handler(new
        {
            packetHash = Hash.ToLowerInvariant(), channelHash = "0a", header = new { payloadType = 5 },
            parsedPayload = new { decrypted = new { sender = "not-a-contact", content = "skip-content" } },
            rawPayload = "skip-bytes",
            observations = new[]
            {
                new { observerId = Id, heardAt = 1000, pathBytes = "abcdef", pathLength = new { hashSize = 3, hopCount = 1 },
                    resolvedPath = new[] { new { confidence = "high", nodes = new[]
                        { new { name = "Relay", publicKey = Key, latitude = 43.25, longitude = -80.5 } } } } }
            }
        });
        using var http = new HttpClient(handler);
        var packet = await new BeaconService("YKF", http).GetChannelPacketAsync(Hash, 0x0A);
        Assert.NotNull(packet);
        Assert.Equal(Hash, packet.PacketHash);
        Assert.Empty(packet.PublicKey);
        var hop = Assert.Single(Assert.Single(packet.Receptions).Hops);
        Assert.Equal(Key.ToUpperInvariant(), hop.PublicKey);
        Assert.Equal(43.25, hop.Latitude);
        Assert.Equal(-80.5, hop.Longitude);
        var metadata = JsonSerializer.Serialize(packet);
        Assert.DoesNotContain("skip-", metadata);
        Assert.DoesNotContain("not-a-contact", metadata);
        Assert.Equal("/api/v1/packets/" + Hash.ToLowerInvariant(), Assert.Single(handler.Routes));
    }

    [Theory]
    [InlineData(Hash, 5, "ab")]
    [InlineData(Hash, 5, "a")]
    [InlineData(Hash, 5, null)]
    [InlineData(Hash, 2, "0a")]
    [InlineData(Hash, 4, "0a")]
    [InlineData("1111111111111111", 5, "0a")]
    public async Task UnrelatedChannelOrPacketNeverMatches(string packetHash, int payloadType, string? channelHash)
    {
        using var http = new HttpClient(new Handler(new { packetHash, channelHash, header = new { payloadType } }));
        Assert.Null(await new BeaconService("YKF", http).GetChannelPacketAsync(Hash, 0x0A));
    }

    [Fact]
    public async Task OnlySingleConfidentFullKeyMatchesCanLinkToAReceiverOrPlaceAHop()
    {
        static object Hop(string confidence, params string[] keys) => new
        {
            confidence, nodes = keys.Select(publicKey => new { publicKey, name = "Relay", latitude = 44, longitude = -78 })
        };
        using var http = new HttpClient(new Handler(new
        {
            packetHash = Hash, header = new { payloadType = 5 }, channelHash = "FF",
            observations = new[]
            {
                new { observerId = Id, heardAt = 1000, pathBytes = "abababababcdab", pathLength = new { hashSize = 1, hopCount = 7 },
                    resolvedPath = new object[]
                    {
                        Hop("ambiguous", Key), Hop("ambiguous", Key, Key[..63] + "1"), Hop("high", Key, "ff"),
                        Hop("high", "ab"), Hop("none", Key), Hop("high", Key),
                        new { confidence = "high", nodes = new[] { new { publicKey = Key, latitude = 91, longitude = 20 } } }
                    } }
            }
        }));
        var packet = await new BeaconService("YKF", http).GetChannelPacketAsync(Hash, 0xff);
        var hops = Assert.Single(packet!.Receptions).Hops;
        Assert.Equal(7, hops.Count);
        Assert.All(hops.Take(6), h => Assert.Null(h.PublicKey));
        Assert.Equal(Key.ToUpperInvariant(), hops[6].PublicKey);
        Assert.All(hops, h => { Assert.Null(h.Latitude); Assert.Null(h.Longitude); });
    }

    [Fact]
    public async Task AreaIndexUsesOnlyPublicFiltersAndMergesPageOverlapWithoutCountingTwice()
    {
        var t = DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeMilliseconds();
        static object Row(string packetHash, int payloadType, int observationCount, long firstHeardAt, long lastHeardAt) =>
            new { packetHash, payloadType, observationCount, firstHeardAt, lastHeardAt };
        var handler = new Handler(
            new { items = new[]
                {
                    Row(Hash.ToLowerInvariant(), 5, 3, t, t + 80),
                    Row("1234567890abcdef", 2, 4, t, t + 100),
                    Row("bad", 5, 2, t, t + 10),
                    Row("4444444444444444", 5, 2, t - 172800000, t),
                    Row("5555555555555555", 5, 0, t, t + 10)
                }, hasMore = true, nextPageCursor = "a+b/c=", nextCursor = t },
            new { items = new[] { Row(Hash, 5, 4, t, t + 120) }, hasMore = true, nextPageCursor = "a+b/c=" });
        using var http = new HttpClient(handler);
        var index = await new BeaconService("YKF", http).GetChannelIndexAsync();
        Assert.Single(index);
        var match = index[Hash.ToLowerInvariant()];
        Assert.Equal(4, match.ObserverCount);
        Assert.Equal(t, match.FirstHeard.ToUnixTimeMilliseconds());
        Assert.Equal(t + 120, match.LastHeard.ToUnixTimeMilliseconds());
        Assert.Equal(TimeSpan.Zero, match.FirstHeard.Offset);
        Assert.Equal(2, handler.Routes.Count);
        Assert.All(handler.Routes, route =>
        {
            Assert.Contains("packets?iata=YKF&payloadType=5&limit=200&since=", route);
            Assert.DoesNotContain(Hash.ToLowerInvariant(), route);
        });
        Assert.EndsWith("&pageCursor=a%2Bb%2Fc%3D", handler.Routes[1]);
    }

    [Fact]
    public async Task HistoryIsRoundedAndBoundedWithoutReplacingTheLiveIndex()
    {
        var now = DateTimeOffset.UtcNow;
        var old = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123);
        var block = old.ToUnixTimeMilliseconds() / 300_000 * 300_000;
        object Row(string packetHash, long firstHeardAt) =>
            new { packetHash, payloadType = 5, observationCount = 2, firstHeardAt, lastHeardAt = firstHeardAt };
        var handler = new Handler(
            new { items = new[] { Row(Hash, now.AddMinutes(-60).ToUnixTimeMilliseconds()) } },
            new { items = new[] { Row("AAAAAAAAAAAAAAAA", block - 120_001), Row(Hash, old.ToUnixTimeMilliseconds()) },
                hasMore = true, nextCursor = 123 },
            new { items = new[] { Row("BBBBBBBBBBBBBBBB", block + 420_001) }, hasMore = true, nextCursor = 124 },
            new { items = Array.Empty<object>() });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        var live = await service.GetChannelIndexAsync();
        var history = await service.GetChannelHistoryAsync(old);
        Assert.Equal(old, Assert.Single(history).Value.FirstHeard);
        Assert.Equal(3, handler.Routes.Count);
        var query = $"/api/v1/packets?iata=YKF&payloadType=5&limit=200&since={block - 120_000}&until={block + 420_000}";
        Assert.Equal(query, handler.Routes[1]);
        Assert.Equal(query + "&cursor=123", handler.Routes[2]);
        var current = await service.GetChannelIndexAsync(incremental: true);
        Assert.Equal(live[Hash], current[Hash]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetChannelHistoryAsync(old, new CancellationToken(true)));
        Assert.Equal(4, handler.Routes.Count);
    }

    [Fact]
    public async Task AutoRefreshOverlapsRecentPacketsWithinOneRegionAndManualRefreshResets()
    {
        var now = DateTimeOffset.UtcNow;
        object Page(string hash, int minutes) => new { items = new[] { new { packetHash = hash,
            payloadType = 5, observationCount = 2, firstHeardAt = now.AddMinutes(minutes).ToUnixTimeMilliseconds(),
            lastHeardAt = now.AddMinutes(minutes).ToUnixTimeMilliseconds() } } };
        var handler = new Handler(Page(Hash, -90), Page("AAAAAAAAAAAAAAAA", -1),
            Page("BBBBBBBBBBBBBBBB", -60), Page("CCCCCCCCCCCCCCCC", -120));
        using var client = new HttpClient(handler);
        var service = new BeaconService("YYZ", client);
        Assert.Single(await service.GetChannelIndexAsync(incremental: true));
        Assert.Equal(2, (await service.GetChannelIndexAsync(incremental: true)).Count);
        var after = long.Parse(handler.Routes[1].Split("since=")[1].Split('&')[0]);
        Assert.InRange(after, now.AddMinutes(-6).ToUnixTimeMilliseconds(), now.ToUnixTimeMilliseconds());
        Assert.Single(await service.GetChannelIndexAsync());
        Assert.Single(await new BeaconService("YVR", client).GetChannelIndexAsync(incremental: true));
        Assert.Contains("iata=YVR", handler.Routes[3]);
    }

    [Fact]
    public async Task IndexStopsAfterEightPagesAndSupportsLegacyNumericCursor()
    {
        var t = DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds();
        var handler = new Handler(Enumerable.Range(1, 8).Select(i => (object)new
        {
            items = new[] { new { packetHash = Hash, payloadType = 5, observationCount = 2, firstHeardAt = t, lastHeardAt = t - 1 } },
            hasMore = true, nextCursor = t - i
        }).ToArray());
        using var http = new HttpClient(handler);
        var index = await new BeaconService("YKF", http).GetChannelIndexAsync();
        Assert.Equal(8, handler.Routes.Count);
        Assert.EndsWith("&cursor=" + (t - 1), handler.Routes[1]);
        Assert.True(index[Hash].FirstHeard <= index[Hash].LastHeard);
    }

    [Fact]
    public async Task ObserverCacheIsScopedToTheAreaSetAndHonoursCancellation()
    {
        object Page(double lat) => new { items = new[] { new { observerId = Id, lat, lng = -79, isObserver = true } } };
        var handler = new Handler(Page(43), Page(44), Page(45));
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        var original = await service.GetObserverLocationsAsync(["ykf", "YYZ"]);
        Assert.Same(original, await service.GetObserverLocationsAsync(["YYZ", "YKF", "ykf"]));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.GetObserverLocationsAsync(["YKF", "YYZ"], stop.Token));
        Assert.Single(handler.Routes);
        Assert.Equal(44, (await service.GetObserverLocationsAsync(["YKF"]))[Id].Latitude);
        Assert.Same(original, await service.GetObserverLocationsAsync(["YYZ", "YKF"]));
        Assert.Equal(45, (await new BeaconService("YVR", client).GetObserverLocationsAsync(["YKF"]))[Id].Latitude);
        Assert.Equal(3, handler.Routes.Count);
    }

    [Fact]
    public async Task WideAreaPacketsUseMultipleBatchesWithinThreePageLimit()
    {
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid().ToString()).ToArray();
        var handler = new Handler(ids.Select(id => (object)new
        {
            items = new[] { new { observerId = id, lat = 43, lng = -79, isObserver = true } },
            hasMore = true, nextPageCursor = "more"
        }).ToArray());
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        var areas = Enumerable.Range(0, 26).Select(i => $"YA{(char)('A' + i)}").ToArray();
        var locations = await service.GetObserverLocationsAsync(areas);
        Assert.Equal(3, handler.Routes.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Contains($"nodes?iatas={string.Join(',', areas.Skip(i * 8).Take(8))}&", handler.Routes[i]);
            Assert.Contains(ids[i], locations.Keys);
        }
        Assert.Same(locations, await service.GetObserverLocationsAsync(areas));
    }

    [Fact]
    public async Task MapBatchesRegionsAndAcceptsOnlyValidAdvertisedPositionsByObserverId()
    {
        static object Node(string observerId, double? lat, double? lng, bool isObserver = true) =>
            new { observerId, lat, lng, isObserver };
        var handler = new Handler(new
        {
            items = new[]
            {
                Node(Id, 42, -79), Node(Id, 40, -70), Node("malformed", 42, -81),
                Node(Guid.NewGuid().ToString(), 0, 0), Node(Guid.NewGuid().ToString(), 91, 23),
                Node(Guid.NewGuid().ToString(), 45, 181), Node(Guid.NewGuid().ToString(), null, 23),
                Node(Guid.NewGuid().ToString(), 45, 35, false)
            }
        });
        using var http = new HttpClient(handler);
        var service = new BeaconService("YKF", http);
        Assert.Empty(await service.GetObserverLocationsAsync(["ABC&more=1"]));
        var locations = await service.GetObserverLocationsAsync(["ykf", "YKF", "", "YOW", "ABC&more=1"]);
        Assert.Contains("nodes?iatas=YKF,YOW&limit=1000", Assert.Single(handler.Routes));
        Assert.Single(locations);
        Assert.Equal(new BeaconObserverLocation(Id, 42, -79), locations[Id.ToUpperInvariant()]);
    }
}
