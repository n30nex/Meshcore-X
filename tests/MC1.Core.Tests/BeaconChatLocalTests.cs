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
        var secret = key ?? ChannelSecrets.PublicChannelSecret;
        var encrypted = ChannelCrypto.Encrypt(stamp, 0, body, secret);
        return new RxLogRecord
        {
            RadioId = Radio, ChannelIndex = Slot, SenderTimestamp = stamp, ReceivedAt = Stamp * 1000L,
            PayloadType = (int)PayloadType.GroupText, PacketPayload = [ChannelCrypto.ChannelHash(secret), .. encrypted],
            PacketHash = "local-only", DecryptStatus = (int)DecryptStatus.Success, DecodedText = body
        };
    }

    [Fact]
    public async Task QueuedPublicNeedsOneExactPublishedHashAndNeverAddsARadioReception()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var message = Message();
        message.Status = (int)MessageStatus.Delivered;
        message.SortDate = Stamp * 1000L;
        var queued = new Dictionary<string, BeaconQueuedMessage>();
        Assert.Null(db.GetBeaconChatLocal(message, queued));
        var candidate = Assert.Single(queued).Value;
        Assert.Equal("390C9B9F78AB6E60", candidate.Hash);
        Assert.Equal(BeaconChatLocal.GroupHash(Packet("Alice: Hello ").PacketPayload), candidate.WithSpaceHash);
        var at = DateTimeOffset.FromUnixTimeSeconds(Stamp);
        var regular = new BeaconChannelSummary(candidate.Hash, 2, at, at);
        var spaced = new BeaconChannelSummary(candidate.WithSpaceHash, 11, at, at);
        var reports = new Dictionary<string, BeaconChannelSummary> { [candidate.WithSpaceHash] = spaced };
        Assert.Equal(spaced, candidate.Match(reports));
        reports[candidate.Hash] = regular;
        Assert.Null(candidate.Match(reports));
        reports.Remove(candidate.WithSpaceHash);
        Assert.Equal(regular, candidate.Match(reports));
        reports[candidate.Hash] = regular with { FirstHeard = at.AddSeconds(121) };
        Assert.Null(candidate.Match(reports));
        reports[candidate.Hash] = spaced;
        Assert.Null(candidate.Match(reports));
        Assert.Empty(db.GetRxLog(Radio));

        db.SaveRxLog(Packet("Different: Hello"));
        Assert.Null(db.GetBeaconChatLocal(message, queued));
        Assert.Empty(queued);
        db.SaveRxLog(Packet());
        Assert.Single(db.GetBeaconChatLocal(message, queued)!.Receptions);
        Assert.Empty(queued);
    }

    [Fact]
    public async Task SyncedHashtagMustMatchTheCurrentStandardSlotAndOnePublishedPacket()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var channel = Public();
        channel.Name = "#ykf";
        channel.Secret = ChannelSecrets.HashSecret(channel.Name);
        db.UpsertChannel(channel);
        var message = Message();
        message.Status = (int)MessageStatus.Delivered;
        message.SortDate = Stamp * 1000L;
        var queued = new Dictionary<string, BeaconQueuedMessage>();
        Assert.Null(db.GetBeaconChatLocal(message, queued, channel.Id));
        var candidate = Assert.Single(queued).Value;
        Assert.Equal(ChannelCrypto.ChannelHash(channel.Secret), candidate.ChannelHash);
        Assert.Equal(BeaconChatLocal.GroupHash(Packet(key: channel.Secret).PacketPayload!), candidate.Hash);
        var report = new BeaconChannelSummary(candidate.Hash, 2, candidate.SentAt, candidate.SentAt);
        Assert.Same(report, candidate.Match(new Dictionary<string, BeaconChannelSummary> { [candidate.Hash] = report }));
        Assert.Null(candidate.Match(new Dictionary<string, BeaconChannelSummary> {
            [candidate.Hash] = report, [candidate.WithSpaceHash] = report with { PacketHash = candidate.WithSpaceHash } }));
        Assert.Empty(db.GetRxLog(Radio));
        var other = Public();
        other.Name = "#test";
        other.Secret = ChannelSecrets.HashSecret(other.Name);
        db.UpsertChannel(other);
        Assert.Null(db.GetBeaconChatLocal(message, queued, channel.Id));
        Assert.Empty(queued);
        other.Name = "#ykf"; // name alone does not make this a standard hashtag
        db.UpsertChannel(other);
        Assert.Null(db.GetBeaconChatLocal(message, queued));
        Assert.Empty(queued);
        db.UpsertChannel(channel);
        var conflict = Packet(key: channel.Secret);
        conflict.PathNodes = null!; // legacy RX row, evidence of traffic without a usable path
        db.SaveRxLog(conflict);
        Assert.Null(db.GetBeaconChatLocal(message, queued));
        Assert.Empty(queued);
    }

    [Fact]
    public async Task QueuedRecoveryExcludesPrivateOutgoingAndPreviouslyRecordedMessages()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        db.UpsertChannel(Public());
        var queued = new Dictionary<string, BeaconQueuedMessage>();
        var messages = Enumerable.Range(0, 6).Select(_ => Message()).ToArray();
        foreach (var m in messages)
        {
            m.Status = (int)MessageStatus.Delivered;
            m.SortDate = Stamp * 1000L;
        }
        messages[0].Direction = (int)MessageDirection.Outgoing;
        messages[1].ContactId = "dm";
        messages[2].PathNodes = [];
        messages[3].SortDate++;
        messages[4].TextType = 1;
        messages[5].TimestampCorrected = true;
        Assert.Empty(db.GetBeaconChatIndex(Radio, Slot, messages, queued: queued));
        Assert.Empty(queued);
        var channel = Public();
        channel.Name = "Public";
        channel.Secret = new byte[16];
        db.UpsertChannel(channel);
        messages[0].Direction = (int)MessageDirection.Incoming;
        Assert.Null(db.GetBeaconChatLocal(messages[0], queued));
        Assert.Empty(queued);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ReceptionPathsSurviveRxBufferReuseBeforeOpeningInspector(int width)
    {
        var message = Message();
        var row = Packet();
        row.PathLength = PathEncoding.Encode(width, 2);
        row.PathNodes = Enumerable.Range(0, 2 * width).Select(i => (byte)(250 + i)).ToArray();
        var expected = PathEncoding.HopHexes(row.PathNodes, width);
        var result = new Dictionary<string, BeaconChatLocal>();
        var capture = new BeaconChatLocal.Capture(row.Id, row.ReceivedAt, row.SenderTimestamp,
            row.PacketPayload, row.PathLength, row.PathNodes, row.Snr, row.Rssi);
        BeaconChatLocal.MatchBatch(Public(), [message], [capture], () => [], result, default);

        var hops = Assert.Single(result[message.Id].Receptions).Hops;
        Array.Clear(row.PathNodes);
        Assert.Equal(2, hops.Count);
        Assert.Equal(expected[1], hops[1]);
        Assert.Equal(expected, hops);
        Assert.Same(hops[0], hops.First());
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
        var unrelated = Packet(key: new byte[16]);
        unrelated.PacketPayload[0] = 0x11;
        db.SaveRxLog(unrelated);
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
    public async Task HashtagMatchesIncomingRepeatsAndOutgoingEchoesWithItsOwnChannelHash()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var channel = Public();
        channel.Name = "#ykf";
        channel.Secret = ChannelSecrets.HashSecret("#ykf");
        channel.Idx = 2;
        Assert.True(BeaconChatLocal.IsEligible(channel));
        Assert.False(channel.IsPublic);
        db.UpsertChannel(channel);

        var incoming = Message();
        var own = Message("Me", "Checking in");
        own.Direction = (int)MessageDirection.Outgoing;
        own.ChannelIndex = incoming.ChannelIndex = channel.Idx;
        var first = Packet(key: channel.Secret);
        first.ChannelIndex = channel.Idx;
        var second = Packet(key: channel.Secret);
        second.ChannelIndex = channel.Idx;
        second.ReceivedAt += 400;
        second.PathLength = PathEncoding.Encode(1, 1);
        second.PathNodes = [0xAB];
        db.SaveRxLog(first);
        db.SaveRxLog(second);
        var local = Assert.Single(db.GetBeaconChatIndex(Radio, 2, [incoming, own])).Value;
        Assert.Equal(ChannelCrypto.ChannelHash(channel.Secret), local.ChannelHash);
        Assert.NotEqual((byte)0x11, local.ChannelHash);
        Assert.Equal(2, local.Receptions.Count);
        Assert.Equal("AB", Assert.Single(local.Receptions[1].Hops));
        Assert.NotEqual("390C9B9F78AB6E60", local.PacketHash);
        Assert.Null(db.GetBeaconChatLocal(own));
        var echo = Packet("Me: Checking in", key: channel.Secret);
        echo.ChannelIndex = channel.Idx;
        db.SaveRxLog(echo);
        Assert.NotEqual(local.PacketHash, db.GetBeaconChatLocal(own)!.PacketHash);
    }

    [Fact]
    public async Task HashtagUsesCurrentNameAndKeyEvenWithSlotReuseAndMatchingLabels()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var channel = Public();
        var message = Message();
        db.SaveRxLog(Packet());
        channel.Name = "#YKF";
        channel.Secret = ChannelSecrets.HashSecret("#ykf");
        db.UpsertChannel(channel);
        var other = Packet(key: ChannelSecrets.HashSecret("#test"));
        other.PacketPayload[0] = ChannelCrypto.ChannelHash(channel.Secret);
        db.SaveRxLog(other);
        Assert.Null(db.GetBeaconChatLocal(message));
        db.SaveRxLog(Packet(key: channel.Secret));
        Assert.Single(db.GetBeaconChatLocal(message)!.Receptions);
        channel.Name = "#test";
        db.UpsertChannel(channel);
        Assert.Null(db.GetBeaconChatLocal(message));
        channel.Secret = ChannelSecrets.HashSecret("#test");
        db.UpsertChannel(channel);
        Assert.Null(db.GetBeaconChatLocal(message));
        db.SaveRxLog(Packet(key: channel.Secret));
        Assert.Single(db.GetBeaconChatLocal(message)!.Receptions);
    }

    [Theory]
    [InlineData("#ykf", "private")]
    [InlineData("#ykf", "#other")]
    [InlineData("ykf", "#ykf")]
    [InlineData("#", "#")]
    [InlineData("#bad name", "#bad name")]
    [InlineData("#-test", "#-test")]
    public async Task EvenAuthenticPrivateOrMalformedChannelPacketsAreExcluded(string name, string passphrase)
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var channel = Public();
        channel.Name = name;
        channel.Secret = ChannelSecrets.HashSecret(passphrase);
        db.UpsertChannel(channel);
        db.SaveRxLog(Packet(key: channel.Secret));
        Assert.False(BeaconChatLocal.IsEligible(channel));
        Assert.Null(db.GetBeaconChatLocal(Message()));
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
