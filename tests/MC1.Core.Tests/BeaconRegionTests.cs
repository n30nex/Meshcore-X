using System.Net;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public class BeaconRegionTests
{
    private sealed class Handler(string body, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task DirectoryUsesProductionOnlyAndMatchesByCodeEvenBeforeSelection()
    {
        var handler = new Handler("""
            [
                {"iata":"yvr","displayName":"Vancouver","lat":49.3,"lon":-123.1},
                {"iata":"YVR","displayName":"Duplicate"},
                {"iata":"YHM","displayName":null,"lat":null,"lon":null},
                {"iata":"YXE","displayName":"Saskatoon","lat":52.1,"lon":-106.6},
                {"iata":"YKG","displayName":"Unusable","lat":0,"lon":0},
                {"iata":"YKF&x=true","displayName":"Invalid"},
                null
            ]
            """);
        using var http = new HttpClient(handler);
        var directory = await new BeaconService(http: http).GetRegionsAsync();
        Assert.Equal("https://live.meshcore.ca/api/v1/iatas", Assert.Single(handler.Requests));
        Assert.Equal(new[] { "YHM", "YVR", "YXE" }, directory.Select(r => r.Code));
        Assert.Equal("YHM · Hamilton, ON", directory[0].Label);
        Assert.Null(directory[0].Latitude);
        Assert.Equal("YVR · Vancouver, BC", directory[1].Label);
        Assert.Equal(49.3, directory[1].Latitude);
        Assert.Equal("YXE · Saskatoon", directory[2].Label);
    }

    [Fact]
    public async Task UnusableDirectorySurfacesFailureAndBundledRegionListWorksOffline()
    {
        using var http = new HttpClient(new Handler("[]"));
        await Assert.ThrowsAsync<BeaconException>(() => new BeaconService(http: http).GetRegionsAsync());
        var all = BeaconRegion.Offline;
        Assert.Equal(48, all.Count);
        Assert.Equal(all.Count, all.DistinctBy(r => r.Code).Count());
        Assert.All(all, r =>
        {
            Assert.Equal(r.Code, BeaconRegion.NormalizeCode(r.Code));
            Assert.False(string.IsNullOrWhiteSpace(r.Name));
            Assert.False(string.IsNullOrWhiteSpace(r.Province));
            Assert.Equal(r.Latitude.HasValue, r.Longitude.HasValue);
        });
        Assert.Equal("YYT", BeaconRegion.Nearest(all, 47.56, -52.71)?.Code);
        Assert.Equal("YUL", BeaconRegion.Nearest(all, 45.52, -73.55)?.Code);
        Assert.Null(BeaconRegion.Nearest(all, double.NaN, -100));
        Assert.Null(BeaconRegion.Nearest(all.Where(r => r.Latitude is null), 45, -80));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("YVR&limit=50")]
    [InlineData("YÜL")]
    [InlineData("YY")]
    public async Task InvalidOrMissingSelectionNeverFetchesAnUnfilteredFeed(string? code)
    {
        var handler = new Handler("{}");
        using var http = new HttpClient(handler);
        var service = new BeaconService(code, http);
        Assert.Empty(service.Region);
        await Assert.ThrowsAsync<BeaconException>(() => service.GetRepeatersAsync());
        await Assert.ThrowsAsync<BeaconException>(() => service.GetChannelIndexAsync());
        await Assert.ThrowsAsync<BeaconException>(() => service.GetNodeAsync(new string('A', 64)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task SelectedRegionDrivesRepeatersNodeSightingsPacketsAndObserverMap()
    {
        var handler = new Handler("""
            {"items":[
              {"id":"aaaaaaaa-1111-2222-3333-444444444444","nodeType":2,"lastSeen":3200,
               "publicKey":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
               "iatas":[{"iata":"YKF","lastHeard":2100},{"iata":"YHZ","lastHeard":1100}]},
              {"id":"bbbbbbbb-1111-2222-3333-444444444444","nodeType":2,"lastSeen":3300,
               "publicKey":"bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
               "iatas":[{"iata":"YKF","lastHeard":2250}]}
            ]}
            """);
        using var http = new HttpClient(handler);
        var service = new BeaconService(" yhz ", http);
        Assert.Equal("YHZ", service.Region);
        var repeater = Assert.Single(await service.GetRepeatersAsync());
        Assert.Equal(1100, repeater.RegionLastHeard!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(repeater, await service.GetNodeAsync(repeater.PublicKey));
        await service.GetChannelIndexAsync();
        await service.GetObserverLocationsAsync();
        Assert.Contains("/nodes?iata=YHZ&", handler.Requests[0]);
        Assert.Contains("/packets?iata=YHZ&", handler.Requests[2]);
        Assert.Contains("/nodes?iatas=YHZ&", handler.Requests[3]);
        Assert.All(handler.Requests, url => Assert.StartsWith("https://live.meshcore.ca/api/v1/", url));
    }

    [Fact]
    public async Task GeoIpOnlyRequestsSelfLookupOnDemandWithoutSendingBeaconData()
    {
        var handler = new Handler("""{"success":true,"country_code":"CA","latitude":49.28,"longitude":-123.12}""");
        using var http = new HttpClient(handler);
        var service = new BeaconGeoIp(http);
        Assert.Empty(handler.Requests);
        var region = await service.SuggestAsync(BeaconRegion.Offline);
        Assert.Equal("YVR", region?.Code);
        Assert.Equal("https://ipwho.is/?fields=success,country_code,latitude,longitude", Assert.Single(handler.Requests));
    }

    [Theory]
    [InlineData("""{"success":true,"country_code":"US","latitude":48.95,"longitude":-123.04}""")]
    [InlineData("""{"success":true,"country_code":"CA","latitude":64.0,"longitude":-135.0}""")]
    [InlineData("""{"success":true,"country_code":"CA","latitude":999,"longitude":0}""")]
    [InlineData("""{"success":true,"country_code":"CA"}""")]
    [InlineData("""{"success":false}""")]
    [InlineData("<html>Unavailable</html>")]
    public async Task GeoIpLeavesChoiceToUserWhenResultIsForeignDistantOrInvalid(string body)
    {
        using var http = new HttpClient(new Handler(body));
        Assert.Null(await new BeaconGeoIp(http).SuggestAsync(BeaconRegion.Offline));
    }

    [Fact]
    public async Task GeoIpDoesNotRetryRateLimitedRequestsOrIgnoreUserCancellation()
    {
        var handler = new Handler("{}", HttpStatusCode.TooManyRequests);
        using var http = new HttpClient(handler);
        var service = new BeaconGeoIp(http);
        Assert.Null(await service.SuggestAsync(BeaconRegion.Offline));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.SuggestAsync(BeaconRegion.Offline, new CancellationToken(true)));
        Assert.Single(handler.Requests);
    }
}
