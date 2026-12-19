using MeshCore;
using Xunit;

namespace MeshCore.Tests;

public partial class ProtocolPortTests
{
    private static byte[] RepairFrame(uint modified = uint.MaxValue)
    {
        byte[] frame = [(byte)ResponseCode.Contact, .. ParserTests.ContactPayload(Key(7), "Test", ContactType.Repeater,
            0x82, [1, 2, 3, 4, 5, 6], 1_700_000_001, 43.123456, -80.234567, modified)];
        frame[34] = 0xA3; // unknown flag bits must survive
        frame[99] = 0xD1; // unused path byte
        frame[124] = 0x80; // after the first name terminator
        return frame;
    }

    private static MeshContact RepairSnapshot() => Assert.IsType<MeshEvent.Contact>(PacketParser.Parse(RepairFrame())).Value;

    [Fact]
    public async Task TimestampRepairReadsWritesAndVerifiesUnderOneLock()
    {
        var expected = RepairSnapshot();
        var verified = RepairFrame((uint)T.ToUnixTimeSeconds());
        var replies = new Queue<byte[]>([RepairFrame(), OkFrame, verified, OkFrame]);
        var (s, transport) = await Started(_ => [replies.Dequeue()]);
        transport.HoldNextSend();
        var repair = s.RepairContactTimestampAsync(expected, T.AddMilliseconds(123));
        await Eventually(() => transport.SendIsWaiting);
        var ordinary = s.UpdateContactAsync(expected);
        await Eventually(() => s.RequestSerializer.WaiterCount == 1);
        transport.ReleaseHeldSend();
        Assert.Equal(T, (await repair).LastModified);
        await ordinary;
        var commands = Sent(transport).Skip(1).ToList();
        Assert.Equal(4, commands.Count);
        Assert.Equal(PacketBuilder.GetContactByKey(expected.PublicKey), commands[0]);
        Assert.Equal(148, commands[1].Length);
        Assert.Equal((byte)CommandCode.UpdateContact, commands[1][0]);
        Assert.Equal(verified[1..], commands[1][1..]);
        Assert.Equal(commands[0], commands[2]);
        Assert.Equal(144, commands[3].Length);
        Assert.True(s.Contacts.NeedsRefresh);
    }

    [Theory]
    [InlineData(1)]   // key
    [InlineData(33)]  // type
    [InlineData(34)]  // flags
    [InlineData(35)]  // path length
    [InlineData(36)]  // path
    [InlineData(100)] // name
    [InlineData(131)] // firmware would truncate this name byte
    [InlineData(132)] // advert
    [InlineData(136)] // latitude
    [InlineData(140)] // longitude
    [InlineData(144)] // last modification
    public async Task TimestampRepairRejectsChangedOrUnsafeSnapshot(int offset)
    {
        var reply = RepairFrame();
        reply[offset] ^= 1;
        var (s, transport) = await Started(_ => [reply]);
        await Assert.ThrowsAsync<MeshCoreException>(() => s.RepairContactTimestampAsync(RepairSnapshot(), T));
        Assert.Equal(2, Sent(transport).Count); // app start + contact read only
    }

    [Fact]
    public async Task TimestampRepairRejectsMissingOrUnexpectedSizeWithoutFallback()
    {
        byte[] longer = [.. RepairFrame(), 0];
        foreach (var reply in new[] { ErrFrame(2), RepairFrame()[..^1], longer })
        {
            var (s, transport) = await Started(_ => [reply]);
            await Assert.ThrowsAsync<MeshCoreException>(() => s.RepairContactTimestampAsync(RepairSnapshot(), T));
            Assert.Equal(2, Sent(transport).Count);
        }
    }

    [Fact]
    public async Task TimestampRepairRejectsInvalidTimesBeforeSending()
    {
        var (s, transport) = await Started();
        var expected = RepairSnapshot();
        await Assert.ThrowsAsync<MeshCoreException>(() => s.RepairContactTimestampAsync(expected with { LastModified = T }, T.AddSeconds(-1)));
        foreach (var time in new[] { DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow.AddDays(1), expected.LastModified, DateTimeOffset.MaxValue })
            await Assert.ThrowsAsync<MeshCoreException>(() => s.RepairContactTimestampAsync(expected, time));
        Assert.Single(Sent(transport));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)] // padding is absent from the decoded model
    [InlineData(144)]
    public async Task TimestampRepairVerifiesEveryByteAndNeverRetriesAWrite(int offset)
    {
        var changed = RepairFrame((uint)T.ToUnixTimeSeconds());
        changed[offset] ^= 1;
        var replies = new Queue<byte[]>([RepairFrame(), OkFrame, changed]);
        var (s, transport) = await Started(_ => [replies.Dequeue()]);
        await Assert.ThrowsAsync<MeshCoreException>(() => s.RepairContactTimestampAsync(RepairSnapshot(), T));
        Assert.Equal(4, Sent(transport).Count);
        Assert.True(s.Contacts.NeedsRefresh);
    }

    [Fact]
    public async Task CancellationDuringInitialContactReadPreventsTheWrite()
    {
        using var cancellation = new CancellationTokenSource();
        var (s, transport) = await Started(_ =>
        {
            cancellation.Cancel();
            return [RepairFrame()];
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            s.RepairContactTimestampAsync(RepairSnapshot(), T, cancellation.Token));
        Assert.Equal(2, Sent(transport).Count);
    }
}
