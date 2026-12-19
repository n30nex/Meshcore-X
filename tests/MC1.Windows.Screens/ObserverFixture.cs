using System.Net;
using System.Text.Json;
using MC1.Core.Services;

/// <summary>Two observers with three distinct arrivals, returned out of order.</summary>
internal sealed class ObserverFixture(BeaconChatLocal packet, long start) : HttpMessageHandler
{
    private const string Park = "aaaaaaaa-1111-2222-3333-444444444444";
    private const string Lake = "bbbbbbbb-1111-2222-3333-444444444444";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        static object Hop(string id, string name, double latitude, double longitude) => new
        {
            confidence = "high", nodes = new[] { new { publicKey = id.PadRight(64, '0'), name, latitude, longitude } }
        };
        var cedar = Hop("42", "Cedar Hill", 43.46, -80.51);
        var pine = Hop("34", "Pine Ridge", 43.49, -80.53);
        object Heard(string observerId, int offset, string pathBytes, params object[] resolvedPath) => new
        {
            observerId, observerName = observerId == Park ? "Oak Park" : "Lakeside", iata = "YKF",
            heardAt = start + offset, pathBytes, resolvedPath, snr = 6, rssi = -97,
            pathLength = new { hashSize = 1, hopCount = resolvedPath.Length }
        };
        object data = request.RequestUri!.AbsolutePath.EndsWith("/nodes") ? new
        {
            items = new[]
            {
                new { observerId = Park, isObserver = true, lat = 43.44, lng = -80.45 },
                new { observerId = Lake, isObserver = true, lat = 43.47, lng = -80.59 }
            }
        } : new
        {
            packet.PacketHash, channelHash = packet.ChannelHash.ToString("X2"), header = new { payloadType = 5 },
            observations = new[] { Heard(Park, 475, "34", pine), Heard(Park, -65, "42", cedar), Heard(Lake, 230, "4234", cedar, pine) }
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(data)) });
    }
}
