using System.Security.Cryptography;
using MC1.Core.Sstv;
using Xunit;

namespace MC1.Core.Tests;

public sealed class S5Tests
{
    [Fact]
    public void PairRequiresAnAddressedReplyAndSeparatesCarriers()
    {
        if (!S5Link.Supported) return;
        using var send = new S5Link();
        using var receive = new S5Link();
        using var unrelated = new S5Link();
        Assert.False(receive.Pair("S4?" + send.Ping[3..], true));
        Assert.True(receive.Pair(send.Ping, true));
        Assert.False(unrelated.Pair(receive.Reply!, false));
        Assert.True(send.Pair(receive.Reply!, false));
        Assert.False(send.Pair(receive.Reply!, false));
        Assert.Equal(send.Code, receive.Code);
        Assert.Equal(send.ChannelKey, receive.ChannelKey);
        Assert.NotEqual(send.FirstId, receive.FirstId);
        byte[] data = [(byte)'F', 0, 1, 0, 0, 1, 2, 3];
        var sent = send.Seal(data);
        Assert.Null(receive.Open(sent, false));
        byte[] corrupt = [.. sent];
        corrupt[^1] ^= 1;
        Assert.Null(receive.Open(corrupt, true));
        Assert.Equal(data, receive.Open(sent, true));
        Assert.Null(receive.Open(sent, true));
        byte[] ok = [(byte)'C', 0, 1];
        var ack = receive.Seal(ok);
        Assert.Equal(ok, send.Open(ack, false));
        Assert.Null(send.Open(ack, false));
        Assert.Null(send.Open(send.Seal(data), true));
    }
}
