using MeshCore;
using Xunit;

namespace MeshCore.Tests;

public partial class ProtocolPortTests
{
    private static readonly ChannelInfo PictureSlot = new(3, "#sstv", new FloodScope.ChannelName("#sstv").ScopeKey());
    private static byte[] PictureInfo()
    {
        var frame = new byte[50];
        frame[0] = 0x12;
        frame[1] = 3;
        "#sstv"u8.CopyTo(frame.AsSpan(2));
        PictureSlot.Secret.CopyTo(frame, 34);
        return frame;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NearbyUsesZeroHopsWithoutScopeOrRetry(bool fail)
    {
        var (s, t) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] :
            [fail ? ErrFrame(1) : OkFrame], firmware: 11);
        var sending = s.SendNearbyDataAsync(PictureSlot, 0xfffc, [77, 67, 66, 1]);
        if (fail) await Assert.ThrowsAsync<MeshCoreException>(() => sending);
        else await sending;
        Assert.Equal(new byte[] {62, 3, 0, 252, 255, 77, 67, 66, 1}, Assert.Single(Sent(t).Where(x => x[0] == 62)));
        Assert.DoesNotContain(Sent(t), x => x[0] == 54);
    }

    [Fact]
    public async Task PictureScopeCannotLeakOrBeSplitByAnotherCommand()
    {
        var (s, t) = await Started(firmware: 11);
        var task = s.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xfffc, "MCB\x01"u8.ToArray());
        await Eventually(() => Sent(t).Count == 2);
        Assert.Equal(new byte[] { 31, 3 }, Sent(t)[1]);
        t.Inject(PictureInfo());
        await Eventually(() => Sent(t).Count == 3);
        Assert.Equal(ScopeFrame("#ykf"), Sent(t)[2]);
        var second = s.SetFloodScopeAsync(new FloodScope.Region("yvr"));
        t.Inject(OkFrame);
        await Eventually(() => Sent(t).Count == 4);
        Assert.Equal(new byte[] { 62, 3, 255, 252, 255, 77, 67, 66, 1 }, Sent(t)[3]);
        t.Inject(OkFrame);
        await Eventually(() => Sent(t).Count == 5);
        Assert.Equal(new byte[] { 54, 0 }, Sent(t)[4]);
        t.Inject(OkFrame);
        await task;
        await Eventually(() => Sent(t).Count == 6);
        Assert.Equal(ScopeFrame("yvr"), Sent(t)[5]);
        t.Inject(OkFrame);
        await second;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PictureNeverRetriesOutsideScope(int failure)
    {
        int step = 0;
        var (s, t) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] :
            [++step == failure ? ErrFrame(1) : OkFrame], firmware: 11);
        var send = s.SendRegionalDataAsync(PictureSlot, new("#ykf"), 0xfffc, [1]);
        if (failure == 3)
        {
            await Assert.ThrowsAsync<ScopeRestoreException>(() => send);
            Assert.False(s.IsRunning);
        }
        else await Assert.ThrowsAsync<MeshCoreException>(() => send);
        Assert.Equal(failure == 1 ? 0 : 1, Sent(t).Count(f => f[0] == 62));
        if (failure != 1) Assert.Equal(new byte[] { 54, 0 }, Sent(t).Last());
    }

    [Fact]
    public async Task PictureCancellationDrainsScopeAndRestoresWithoutSending()
    {
        var (s, t) = await Started(firmware: 11);
        using var cts = new CancellationTokenSource();
        var send = s.SendRegionalDataAsync(PictureSlot, new("#ykf"), 0xfffc, [1], cts.Token);
        await Eventually(() => Sent(t).Count == 2);
        t.Inject(PictureInfo());
        await Eventually(() => Sent(t).Count == 3);
        cts.Cancel();
        t.Inject(OkFrame);
        await Eventually(() => Sent(t).Count == 4);
        Assert.Equal(new byte[] { 54, 0 }, Sent(t).Last());
        t.Inject(OkFrame);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.DoesNotContain(Sent(t), f => f[0] == 62);
    }

    [Fact]
    public async Task ChangedSlotAndOldProtocolCannotTransmit()
    {
        var changed = PictureInfo();
        changed[34] ^= 1;
        var (s, t) = await Started(_ => [changed], firmware: 11);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xfffc, [1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.AddChannelIfEmptyAsync(PictureSlot));
        Assert.All(Sent(t).Skip(1), f => Assert.Equal(31, f[0]));
        var (old, mock) = await Started(firmware: 10);
        await Assert.ThrowsAsync<InvalidOperationException>(() => old.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xfffc, [1]));
        Assert.Single(Sent(mock));
    }
}
