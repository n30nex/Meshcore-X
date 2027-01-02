using MeshCore;
using Xunit;

namespace MeshCore.Tests;

public partial class ProtocolPortTests
{
    private static byte[] PictureEnvelope(byte path = 2, int actual = 4, int? declared = null, ushort type = 0xfffc)
    {
        var frame = new byte[9 + actual];
        frame[0] = (byte)ResponseCode.ChannelDataReceived;
        frame[4] = 3;
        frame[5] = path;
        frame[6] = (byte)type;
        frame[7] = (byte)(type >> 8);
        frame[8] = (byte)(declared ?? actual);
        frame.AsSpan(9).Fill(0x55);
        return frame;
    }

    [Fact]
    public void PictureDatagramAcceptsOnlyDirectOrARepresentableFloodPath()
    {
        for (int path = 0; path < 256; path++)
        {
            var parsed = PacketParser.Parse(PictureEnvelope((byte)path));
            // Widths 1, 2 and 3 allow up to 63, 32 and 21 hops respectively.
            if (path is <= 0x60 or (>= 0x80 and <= 0x95) or 0xff)
                Assert.Equal((byte)path, Assert.IsType<MeshEvent.ChannelDataReceived>(parsed).Datagram.PathLength);
            else
                Assert.IsType<MeshEvent.ParseFailure>(parsed);
        }
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(1, 1, true)]
    [InlineData(27, 26, false)]
    [InlineData(27, 28, false)]
    [InlineData(160, 160, true)]
    [InlineData(161, 161, false)]
    public void PictureDatagramRequiresExactBodyLength(int actual, int declared, bool valid)
    {
        var parsed = PacketParser.Parse(PictureEnvelope(actual: actual, declared: declared));
        if (valid)
            Assert.Equal(actual, Assert.IsType<MeshEvent.ChannelDataReceived>(parsed).Datagram.Data.Length);
        else
            Assert.IsType<MeshEvent.ParseFailure>(parsed);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void OtherDatagramTypesKeepTheirExistingLengthAndPathHandling(int declared)
    {
        var parsed = PacketParser.Parse(PictureEnvelope(0xc1, 4, declared, 0xfffd));
        var datagram = Assert.IsType<MeshEvent.ChannelDataReceived>(parsed).Datagram;
        Assert.Equal(0xc1, datagram.PathLength);
        Assert.Equal(Math.Min(4, declared), datagram.Data.Length);
    }

    [Fact]
    public async Task PictureDatagramMalformedRepliesDoNotStallOrSkipTheNextValidMessage()
    {
        int reads = 0;
        var (s, t) = await Started(_ => [++reads switch
        {
            1 => new byte[] { (byte)ResponseCode.ChannelDataReceived, 0 },
            2 => PictureEnvelope(declared: 9),
            3 => PictureEnvelope(0xf1),
            4 => PictureEnvelope(0xff),
            _ => new byte[] { (byte)ResponseCode.NoMoreMessages }
        }]);
        var next = Assert.IsType<MessageResult.Datagram>(await s.GetMessageAsync()).Value;
        Assert.Equal(0xff, next.PathLength);
        Assert.Equal(4, reads);
        Assert.All(Sent(t).Skip(1), command => Assert.Equal(PacketBuilder.GetMessage(), command));
        Assert.IsType<MessageResult.NoMoreMessages>(await s.GetMessageAsync());
    }

    [Fact]
    public async Task PictureDatagramUnrelatedParseFailuresDoNotConsumeThePendingRead()
    {
        var (s, t) = await Started(_ => [[0x7f], [0x0c, 1], PictureEnvelope()]);
        var next = Assert.IsType<MessageResult.Datagram>(await s.GetMessageAsync()).Value;
        Assert.Equal(2, next.PathLength);
        Assert.Single(Sent(t).Skip(1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PictureAuthorizationExpiresDuringScopeWaitAndRequiresConfirmedCleanup(bool resetRejected)
    {
        var (s, t) = await Started(firmware: 11);
        int valid = 1, checks = 0;
        var send = s.SendRegionalDataAsync(PictureSlot, new("#ykf"), 0xfffc, [1], authorize: () =>
        {
            Interlocked.Increment(ref checks);
            return Volatile.Read(ref valid) == 1;
        });
        await Eventually(() => Sent(t).Count == 2);
        t.Inject(PictureInfo());
        await Eventually(() => Sent(t).Count == 3);
        Assert.Equal(ScopeFrame("#ykf"), Sent(t)[2]);
        Assert.Equal(0, checks);
        Volatile.Write(ref valid, 0);
        t.Inject(OkFrame);
        await Eventually(() => Sent(t).Count == 4);
        Assert.Equal(new byte[] { 54, 0 }, Sent(t)[3]);
        Assert.False(send.IsCompleted);
        t.Inject(resetRejected ? ErrFrame(1) : OkFrame);
        if (resetRejected) await Assert.ThrowsAsync<ScopeRestoreException>(() => send);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Equal(1, checks);
        Assert.Equal(!resetRejected, s.IsRunning);
        Assert.Equal(4, Sent(t).Count);
        Assert.DoesNotContain(Sent(t), f => f[0] == 62);
    }

    [Fact]
    public async Task PictureAuthorizationRunsAfterNearbySlotCheckWithoutScopeOrRetransmission()
    {
        var (s, t) = await Started(firmware: 11);
        int checks = 0;
        var send = s.SendNearbyDataAsync(PictureSlot, 0xfffc, [1], authorize: () =>
        {
            Interlocked.Increment(ref checks);
            return false;
        });
        await Eventually(() => Sent(t).Count == 2);
        Assert.Equal(0, checks);
        t.Inject(PictureInfo());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.Equal(1, checks);
        Assert.True(s.IsRunning);
        Assert.Equal(new byte[] { 31, 3 }, Assert.Single(Sent(t).Skip(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PictureAuthorizationAllowsJustOneWrite(bool nearby)
    {
        var (s, t) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] : [OkFrame], firmware: 11);
        int checks = 0;
        bool Allow() => Interlocked.Increment(ref checks) == 1;
        if (nearby) await s.SendNearbyDataAsync(PictureSlot, 0xfffc, [1], authorize: Allow);
        else await s.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xfffc, [1], authorize: Allow);
        Assert.Equal(1, checks);
        Assert.Single(Sent(t), f => f[0] == 62);
        Assert.Equal(nearby ? 0 : 2, Sent(t).Count(f => f[0] == 54));
    }

    [Fact]
    public async Task PictureCancellationDuringAuthorizationStillRestoresWithoutWriting()
    {
        using var cts = new CancellationTokenSource();
        var (s, t) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] : [OkFrame], firmware: 11);
        var send = s.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xfffc, [1], cts.Token, () =>
        {
            cts.Cancel();
            return true;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.True(s.IsRunning);
        Assert.Equal(new byte[] { 31, 54, 54 }, Sent(t).Skip(1).Select(frame => frame[0]).ToArray());
        Assert.Equal(new byte[] { 54, 0 }, Sent(t).Last());
    }
}
