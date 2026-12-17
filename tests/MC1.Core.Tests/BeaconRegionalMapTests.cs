using System.Net;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BeaconRegionalMapTests
{
    private static readonly string Key = new('A', 64);
    private static readonly string Second = Key[..62] + "BB";

    private sealed class Pages(params object[] pages) : HttpMessageHandler
    {
        public List<string> Queries { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("https://live.meshcore.ca/api/v1/nodes", request.RequestUri!.GetLeftPart(UriPartial.Path));
            var response = JsonSerializer.Serialize(pages[Queries.Count]);
            Queries.Add(request.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        }
    }

    private static object Node(string key, long heard, double? lat, double? lng, int type = 2) => new
    {
        id = Guid.NewGuid(), name = "Ridge", nodeType = type, publicKey = key, lastSeen = 8000,
        lat, lng, iatas = new[]
        {
            new { iata = "ykf", lastHeard = heard }, new { iata = "YKF", lastHeard = heard / 2 },
            new { iata = "invalid", lastHeard = 7000L }, new { iata = "YYZ", lastHeard = 6000L }
        }
    };

    [Fact]
    public async Task UsesRegionalTimesFullKeysAndEscapedCursorAcrossPages()
    {
        var handler = new Pages(
            new
            {
                hasMore = true, nextPageCursor = "next&foo=1",
                items = new[] { Node(Key, 1000, 43, -81), Node(Second, 3000, null, null), Node("abcd", 2000, 44, -80) }
            },
            new
            {
                items = new[] { Node(Key.ToLowerInvariant(), 4000, 44, -80), Node(new string('C', 64), 0, 44, -80),
                    Node(new string('D', 64), 5000, 44, -80, type: 1) }
            });
        using var http = new HttpClient(handler);
        var nodes = await new BeaconService("ykf", http).GetRegionalRepeatersAsync();
        Assert.Equal(new[] { Key, Second }, nodes.Select(n => n.PublicKey));
        Assert.Equal(44, nodes[0].Latitude);
        Assert.Equal(-80, nodes[0].Longitude);
        Assert.Equal(4000, nodes[0].RegionLastHeard!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(new[] { "YYZ", "YKF" }, nodes[0].HeardIn.Select(a => a.Iata));
        Assert.Null(nodes[1].Latitude);
        Assert.Null(nodes[1].Longitude);
        Assert.Equal(2, handler.Queries.Count);
        Assert.All(handler.Queries, q => Assert.StartsWith("?iata=YKF&type=2&limit=200&sort=lastSeen&order=desc", q));
        Assert.EndsWith("&pageCursor=next%26foo%3D1", handler.Queries[1]);
    }

    [Theory]
    [InlineData(91, -80d)]
    [InlineData(44, 181d)]
    [InlineData(0, 0d)]
    [InlineData(44, null)]
    public async Task KeepsBadPositionsInListWithoutInventingMarkers(double lat, double? lng)
    {
        using var http = new HttpClient(new Pages(new { items = new[] { Node(Key, 1000, lat, lng) } }));
        var node = Assert.Single(await new BeaconService("YKF", http).GetRegionalRepeatersAsync());
        Assert.Null(node.Latitude);
        Assert.Null(node.Longitude);
    }

    [Fact]
    public async Task StopsAtFourPagesAndRequiresAnExplicitRegion()
    {
        var handler = new Pages(Enumerable.Range(1, 4).Select(n => (object)new
        {
            items = new[] { Node(Key, n, 44, -80) }, hasMore = true, nextCursor = n
        }).ToArray());
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<BeaconException>(() => new BeaconService(null, http).GetRegionalRepeatersAsync());
        var service = new BeaconService("YKF", http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetRegionalRepeatersAsync(new CancellationToken(true)));
        Assert.Empty(handler.Queries);
        var node = Assert.Single(await service.GetRegionalRepeatersAsync());
        Assert.Equal(4, node.RegionLastHeard!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(4, handler.Queries.Count);
    }
}
