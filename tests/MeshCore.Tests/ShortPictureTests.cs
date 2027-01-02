using MeshCore;
using Xunit;

namespace MeshCore.Tests;

public partial class ProtocolPortTests
{
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    public async Task ShortPictureTrafficUsesScopedTextAndRestoresTheDefault(int protocol)
    {
        var (session, transport) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] : [OkFrame],
            firmware: (byte)protocol);
        string text = "S4?" + new string('A', 40);
        await session.SendRegionalTextAsync(PictureSlot, new("ykf"), text, shortPacket: true);
        var commands = Sent(transport).Skip(1).ToList();
        Assert.Equal(4, commands.Count);
        Assert.Equal(new byte[] { 31, 3 }, commands[0]);
        Assert.Equal(ScopeFrame("#ykf"), commands[1]);
        Assert.Equal(new byte[] { 3, 0, 3 }, commands[2][..3]);
        Assert.Equal(text, System.Text.Encoding.ASCII.GetString(commands[2].AsSpan(7)));
        Assert.Equal(new byte[] { 54, 0 }, commands[3]);
    }

    [Fact]
    public async Task ShortPictureChecksCannotEnableBinaryOrUnscopedTraffic()
    {
        var (old, unsupported) = await Started(firmware: 7);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            old.SendRegionalTextAsync(PictureSlot, new("ykf"), "S4?", shortPacket: true));
        Assert.Single(Sent(unsupported));

        var (radio, tx) = await Started(firmware: 8);
        await Assert.ThrowsAsync<InvalidOperationException>(() => radio.SendRegionalDataAsync(PictureSlot, new("ykf"), 0xffff, [1]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => radio.SendRegionalTextAsync(PictureSlot, new("ykf"), "S5?"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            radio.SendRegionalTextAsync(PictureSlot, new("ykf"), new string('A', 81), shortPacket: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            radio.SendRegionalTextAsync(PictureSlot, new("#"), "S4?", shortPacket: true));
        Assert.Single(Sent(tx));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(11)]
    public async Task PrivatePictureRechecksAuthorizationAfterTheScopedCommand(int protocol)
    {
        var (session, tx) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] : [OkFrame], firmware: (byte)protocol);
        bool Allowed() => !Sent(tx).Any(frame => frame is [54, 0, _, ..]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => session.SendRegionalTextAsync(
            PictureSlot, new("ykf"), "S4?", shortPacket: true, authorize: Allowed));
        Assert.DoesNotContain(Sent(tx), cmd => cmd[0] is 3 or 62);
        Assert.Equal(new byte[] { 54, 0 }, Sent(tx).Last());
        Assert.True(session.IsRunning);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task ShortPictureFailsClosedIfTheScopeOrSendFails(int failure)
    {
        int step = 0;
        var (session, tx) = await Started(cmd => cmd[0] == 31 ? [PictureInfo()] :
            [++step == failure ? ErrFrame(1) : OkFrame], firmware: 8);
        var send = session.SendRegionalTextAsync(PictureSlot, new("ykf"), "S4?", shortPacket: true);
        if (failure == 3)
        {
            await Assert.ThrowsAsync<ScopeRestoreException>(() => send);
            Assert.False(session.IsRunning);
        }
        else await Assert.ThrowsAsync<MeshCoreException>(() => send);
        Assert.Equal(failure == 1 ? 0 : 1, Sent(tx).Count(cmd => cmd[0] == 3));
        if (failure != 1) Assert.Equal(new byte[] { 54, 0 }, Sent(tx).Last());
    }
}
