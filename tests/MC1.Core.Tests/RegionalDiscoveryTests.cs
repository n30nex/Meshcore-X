using System.Net;
using System.Text.Json;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class RegionalDiscoveryTests
{
    private sealed class Directory : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            var uri = request.RequestUri!;
            Assert.Equal("https://live.meshcore.ca/api/v1/nodes", uri.GetLeftPart(UriPartial.Path));
            var type = uri.Query.Contains("type=3") ? 3 : 4;
            Assert.Equal($"?iata=YKF&type={type}&limit=100&sort=lastSeen&order=desc", uri.Query);
            object Row(int t, char key, string iata, long heard) => new
            {
                id = Guid.NewGuid(), name = "Lookout", nodeType = t, publicKey = new string(key, 64),
                lastSeen = 24000, iatas = new[] { new { iata, lastHeard = heard } }
            };
            var id = (char)('A' + type);
            var json = JsonSerializer.Serialize(new
            {
                items = new[] { Row(type, id, "ykf", 5000), Row(type, id, "YKF", 10000 + type),
                    Row(type, 'A', "YYZ", 23000), Row(1, 'B', "YKF", 12000), Row(type, '!', "YKF", 9000) }
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }

    [Fact]
    public async Task ServiceDirectoryDeduplicatesKeysAndRequiresAreaTypeAndIdentity()
    {
        using var http = new HttpClient(new Directory());
        var rows = await new BeaconService("ykf", http).GetCommunityServicesAsync();
        Assert.Equal(new[] { ContactType.Sensor, ContactType.Room }, rows.Select(r => r.Type));
        Assert.Equal(10004, rows.First().Node.RegionLastHeard!.Value.ToUnixTimeMilliseconds());
        await Assert.ThrowsAsync<BeaconException>(() => new BeaconService("", http).GetCommunityServicesAsync());
    }

    [Fact]
    public async Task RecentChannelsRequireVerifiedPublicTrafficWithoutCountingRepeatCopies()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        const string radio = "test-radio";
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var stamp = (uint)now.ToUnixTimeSeconds();
        var secret = ChannelSecrets.PublicChannelSecret;
        db.UpsertChannel(new() { RadioId = radio, Idx = 2, Name = "Renamed", Secret = secret });
        db.UpsertChannel(new() { RadioId = radio, Idx = 3, Name = "#looks-public", Secret = new byte[16] });
        db.UpsertChannel(new() { RadioId = radio, Idx = 4, Name = "Private", Secret = [1, ..new byte[15]] });
        db.SaveMessage(new() { RadioId = radio, ChannelIndex = 2, SenderName = "Alice", Text = "Hello", Timestamp = stamp });
        var body = ChannelCrypto.Encrypt(stamp, 0, "Alice: Hello", secret);
        for (var i = 0; i < 2; i++)
            db.SaveRxLog(new() { RadioId = radio, ChannelIndex = 2, SenderTimestamp = stamp,
                ReceivedAt = now.ToUnixTimeMilliseconds() + i, PayloadType = (int)PayloadType.GroupText,
                PacketPayload = [ChannelCrypto.ChannelHash(secret), ..body], PathLength = 0, PathNodes = [] });
        var index = new Dictionary<string, BeaconChannelSummary>();
        var row = Assert.Single(ChannelActivity.Read(db, radio, index, now.AddSeconds(2)));
        Assert.Equal(("Public", 1, 0), (row.Name, row.Local, row.Regional));
        var key = Assert.Single(db.GetBeaconChatIndex(radio, 2, db.GetChannelMessages(radio, 2))).Value.PacketHash;
        index.Add(key, new(key, 11, now, now));
        Assert.Equal(1, Assert.Single(ChannelActivity.Read(db, radio, index, now.AddSeconds(2))).Regional);
        Assert.Equal(0, Assert.Single(ChannelActivity.Read(db, radio, index, now.AddDays(3))).Regional);
        Assert.Throws<OperationCanceledException>(() => ChannelActivity.Read(db, radio, index, now, new CancellationToken(true)));
    }

    [Fact]
    public async Task TelemetryIsScopedAndSkipsFutureOrNeighbourOnlySnapshots()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var key = new byte[32];
        db.SaveSnapshot(new() { PublicKey = key, RadioId = "test", CapturedAt = 3, BatteryMv = 3818 });
        db.SaveSnapshot(new() { PublicKey = key, RadioId = "test", CapturedAt = 4, NeighboursJson = "[]" });
        db.SaveSnapshot(new() { PublicKey = key, RadioId = "test", CapturedAt = 6, BatteryMv = 1000 });
        db.SaveSnapshot(new() { PublicKey = key, RadioId = "other", CapturedAt = 4, BatteryMv = 2000 });
        Assert.Equal(3818, db.GetLatestTelemetry("test", key, 5)?.BatteryMv);
        Assert.Null(db.GetLatestTelemetry("test", [0xff, ..new byte[31]], 5));
    }
}
