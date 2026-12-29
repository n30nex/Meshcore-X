using System.Net;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BeaconRequestTests
{
    private const string Hash = "ADDEFF9876543210";

    private sealed class Handler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => respond(Interlocked.Increment(ref Calls), token);
    }

    private static HttpResponseMessage Json(object body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };

    private static HttpResponseMessage Page(int count, bool more, string hash = Hash)
    {
        long at = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds();
        object Row(string packetHash) => new { packetHash, payloadType = 5, observationCount = count,
            firstHeardAt = at, lastHeardAt = at };
        return Json(new { items = new[] { Row(hash), Row("invalid") }, hasMore = more, nextCursor = at });
    }

    [Fact]
    public async Task OverlappingChatRefreshSharesPagesAndCanPublishValidatedRowsEarly()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (n, token) =>
        {
            if (n == 1) return Page(2, true);
            requested.TrySetResult();
            await release.Task.WaitAsync(token);
            return Page(5, false);
        });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        List<IReadOnlyList<BeaconChannelSummary>> snapshots = [];
        service.ChannelPageReady += snapshots.Add;
        using var stop = new CancellationTokenSource();
        var first = service.GetChannelIndexAsync(stop.Token, incremental: true);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = service.GetChannelIndexAsync(incremental: true);
        Assert.False(second.IsCompleted);
        Assert.Equal(2, Assert.Single(Assert.Single(snapshots)).ObserverCount);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        release.SetResult();
        Assert.Equal(5, (await second)[Hash].ObserverCount);
        Assert.Equal(2, Assert.Single(Assert.Single(snapshots)).ObserverCount);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ManualResetCannotBeOverwrittenByAnOlderAutomaticRequest()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const string current = "1234567890ABCDEF";
        var handler = new Handler(async (n, token) =>
        {
            if (n == 1)
            {
                await release.Task.WaitAsync(token);
                return Page(1, true);
            }
            return n == 2 ? Page(3, false, current) : Json(new { items = Array.Empty<object>() });
        });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        List<IReadOnlyList<BeaconChannelSummary>> snapshots = [];
        service.ChannelPageReady += snapshots.Add;
        var earlier = service.GetChannelIndexAsync(incremental: true);
        Assert.True((await service.GetChannelIndexAsync()).ContainsKey(current));
        release.SetResult();
        await earlier;
        var later = await service.GetChannelIndexAsync(incremental: true);
        Assert.Equal(current, Assert.Single(later).Key);
        Assert.Empty(snapshots);
    }

    [Fact]
    public async Task OpeningChatDuringManualScanReusesTheFullRefresh()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            return Page(3, false);
        });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        var manual = service.GetChannelIndexAsync();
        var automatic = service.GetChannelIndexAsync(incremental: true);
        release.SetResult();
        Assert.Same(await manual, await automatic);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task PacketReadsShareOnlyInFlightWorkAndValidateEachChannel()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            return Json(new { packetHash = Hash, channelHash = "0a", header = new { payloadType = 5 } });
        });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        var a = service.GetChannelPacketAsync(Hash, 10);
        var b = service.GetChannelPacketAsync(Hash.ToLowerInvariant(), 10);
        var c = service.GetChannelPacketAsync(Hash, 11);
        Assert.Equal(2, handler.Calls);
        release.SetResult();
        Assert.NotNull(await a);
        Assert.Same(await a, await b);
        Assert.Null(await c);
        Assert.NotNull(await service.GetChannelPacketAsync(Hash, 10));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task LastReaderCancelsTransportAndSubsequentRequestStartsCleanly()
    {
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new Handler(async (n, token) =>
        {
            if (n == 1)
            {
                // A later token callback can resume Delay inline and dispose an earlier
                // registration before it runs. Observe cancellation in the transport itself.
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    cancelled.TrySetResult();
                    throw;
                }
            }
            return Page(2, false);
        });
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        using var stop = new CancellationTokenSource();
        var query = service.GetChannelIndexAsync(stop.Token, incremental: true);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => query);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(await service.GetChannelIndexAsync(incremental: true));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class UnknownLength(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task UnknownLengthResponsesRespectDecodedByteLimit(int extra)
    {
        var content = new byte[2 * 1024 * 1024 + extra];
        Array.Fill(content, (byte)32);
        """{"items":[]}"""u8.CopyTo(content);
        var handler = new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnknownLength(content))
        }));
        using var client = new HttpClient(handler);
        var service = new BeaconService("YKF", client);
        if (extra == 0) Assert.Empty(await service.GetChannelIndexAsync());
        else await Assert.ThrowsAsync<BeaconException>(() => service.GetChannelIndexAsync());
    }
}
