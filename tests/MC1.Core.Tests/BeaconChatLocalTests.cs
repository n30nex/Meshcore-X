using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BeaconChatLocalTests
{
    private const uint Stamp = 1_700_000_000;
    private const int Slot = 3;
    private const string Radio = "test-radio";

    private static ChannelRecord Public() => new()
    {
        RadioId = Radio, Idx = Slot, Name = "Renamed", Secret = ChannelSecrets.PublicChannelSecret
    };

    private static MessageRecord Message(string sender = "Alice", string text = "Hello") => new()
    {
        RadioId = Radio, ChannelIndex = Slot, SenderName = sender, Text = text, Timestamp = Stamp
    };

    private static RxLogRecord Packet(string body = "Alice: Hello", uint stamp = Stamp, byte[]? key = null)
    {
        var encrypted = ChannelCrypto.Encrypt(stamp, 0, body, key ?? ChannelSecrets.PublicChannelSecret);
        return new RxLogRecord
        {
            RadioId = Radio, ChannelIndex = Slot, SenderTimestamp = stamp, ReceivedAt = Stamp * 1000L,
            PayloadType = (int)PayloadType.GroupText, PacketPayload = [0x11, .. encrypted],
            PacketHash = "local-only", DecryptStatus = (int)DecryptStatus.Success, DecodedText = body
        };
    }

    [Fact]
    public async Task BatchUsesWireTimeAndMatchesExactSenderAndBodyForIncomingAndOwnEchoes()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var incoming = Message();
        incoming.TimestampCorrected = true;
        incoming.Timestamp = Stamp + 120;
        incoming.SenderTimestamp = Stamp;
        var own = Message("Me", "Another: message");
        own.Direction = (int)MessageDirection.Outgoing;
        db.SaveMessage(own);
        var echo = Packet("Me: Another: message");
        db.SaveRxLog(echo);
        db.SaveRepeat(new MessageRepeatRecord { MessageId = own.Id, RxLogEntryId = echo.Id });

        var repeat = Packet();
        repeat.ReceivedAt += 250;
        repeat.PathLength = PathEncoding.Encode(3, 2);
        repeat.PathNodes = [1, 2, 3, 0, 10, 255];
        repeat.Rssi = -97;
        repeat.Snr = -3.25;
        db.SaveRxLog(repeat);
        db.SaveRxLog(Packet());

        var index = db.GetBeaconChatIndex(Radio, Slot, [incoming, own, Message("alice"), Message("Alice", "Hello!")]);
        Assert.Equal(2, index.Count);
        var match = index[incoming.Id];
        // Independent SHA-256 vector for 05 || 11 || MAC || encrypted group body.
        Assert.Equal("390C9B9F78AB6E60", match.PacketHash);
        Assert.Equal((byte)0x11, match.ChannelHash);
        Assert.Equal(2, match.Receptions.Count);
        Assert.Empty(match.Receptions[0].Hops);
        Assert.Equal(new[] { "010203", "000AFF" }, match.Receptions[1].Hops);
        Assert.Equal(Time.FromMs(repeat.ReceivedAt), match.Receptions[1].ReceivedAt);
        Assert.Equal(-97, match.Receptions[1].Rssi);
        Assert.Equal(-3.25, match.Receptions[1].Snr);
        Assert.NotEqual(match.PacketHash, index[own.Id].PacketHash);
        Assert.Equal(index[own.Id].PacketHash, db.GetBeaconChatLocal(own)!.PacketHash);
        Assert.All(db.GetRxLog(Radio), r => Assert.Equal("local-only", r.PacketHash));
    }

    [Fact]
    public async Task RequiresPublicKeyEvenWhenSlotNameOrStoredDecodeSaysPublic()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var message = Message();
        var channel = Public();
        Assert.True(BeaconChatLocal.IsPublic(channel));
        Assert.False(BeaconChatLocal.IsPublic(null));
        db.UpsertChannel(channel);
        // Simulate an earlier private packet with the same single-byte channel identifier.
        db.SaveRxLog(Packet(key: new byte[16]));
        Assert.Null(db.GetBeaconChatLocal(message));
        db.SaveRxLog(Packet());
        Assert.NotNull(db.GetBeaconChatLocal(message));
        channel.Name = "Public";
        channel.Secret = new byte[16];
        db.UpsertChannel(channel);
        Assert.False(BeaconChatLocal.IsPublic(channel));
        Assert.Null(db.GetBeaconChatLocal(message));
        channel.Secret = ChannelSecrets.PublicChannelSecret;
        db.UpsertChannel(channel);
        message.ContactId = "dm";
        Assert.Null(db.GetBeaconChatLocal(message));
        Assert.Empty(db.GetBeaconChatIndex(Radio, Slot, [message]));
        message.ChannelIndex = null;
        Assert.Null(db.GetBeaconChatLocal(message));
    }

    [Fact]
    public async Task RejectsOtherRadioSlotTypeTimestampInvalidPathAndCorruptPacketEvenWithRepeatLink()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var message = Message();
        db.SaveMessage(message);

        var radio = Packet();
        radio.RadioId = "other";
        var slot = Packet();
        slot.ChannelIndex = Slot + 1;
        var type = Packet();
        type.PayloadType = (int)PayloadType.GroupData;
        var time = Packet(stamp: Stamp + 1);
        time.SenderTimestamp = Stamp;
        var path = Packet();
        path.PathLength = PathEncoding.Encode(2, 1);
        var corrupt = Packet();
        corrupt.PacketPayload[^1] ^= 1;
        var channelHash = Packet();
        channelHash.PacketPayload[0] ^= 1;
        var sender = Packet("Mallory: Hello");
        sender.DecodedText = "Alice: Hello";
        foreach (var row in new[] { radio, slot, type, time, path, corrupt, channelHash, sender, Packet(stamp: Stamp - 1) })
        {
            db.SaveRxLog(row);
            db.SaveRepeat(new MessageRepeatRecord { MessageId = message.Id, RxLogEntryId = row.Id });
        }
        Assert.Null(db.GetBeaconChatLocal(message));
    }

    [Fact]
    public async Task RepeatedCiphertextStillRequiresValidPerReceptionMetadataAndCurrentLog()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var message = Message();
        var wrongTime = Message();
        wrongTime.Timestamp++;
        var original = Packet();
        db.SaveRxLog(original);
        var copy = Packet();
        copy.PacketPayload = original.PacketPayload.ToArray();
        copy.SenderTimestamp = Stamp + 1;
        db.SaveRxLog(copy);
        var index = db.GetBeaconChatIndex(Radio, Slot, [message, wrongTime]);
        Assert.Single(index);
        Assert.Single(index[message.Id].Receptions);
        var echo = Packet();
        echo.PacketPayload = original.PacketPayload.ToArray();
        echo.ReceivedAt += 100;
        echo.Rssi = -111;
        db.SaveRxLog(echo);
        var fresh = db.GetBeaconChatIndex(Radio, Slot, [message, wrongTime]);
        Assert.Equal(2, fresh[message.Id].Receptions.Count);
        Assert.Equal(-111, fresh[message.Id].Receptions[1].Rssi);
        Assert.Throws<OperationCanceledException>(() =>
            db.GetBeaconChatIndex(Radio, Slot, [message], new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task OnlyOneVerifiedLinkedHashCanResolveAmbiguousDecodedMessages()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var message = Message();
        db.SaveMessage(message);
        var first = Packet();
        var second = Packet("Alice:  Hello");
        db.SaveRxLog(first);
        db.SaveRxLog(second);
        Assert.Null(db.GetBeaconChatLocal(message));
        db.SaveRepeat(new MessageRepeatRecord { MessageId = message.Id, RxLogEntryId = first.Id });
        var match = db.GetBeaconChatLocal(message);
        Assert.Equal("390C9B9F78AB6E60", match!.PacketHash);
        Assert.Single(match.Receptions);
        db.SaveRepeat(new MessageRepeatRecord { MessageId = message.Id, RxLogEntryId = second.Id });
        Assert.Null(db.GetBeaconChatLocal(message));
    }
}
