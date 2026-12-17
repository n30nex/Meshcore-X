using System.Text;
using MeshCore;
using Xunit;

namespace MeshCore.Tests;

public class FrameProcessingTests
{
    [Fact]
    public void DecoderHandlesEverySplitOfNoiseOversizeAndBackToBackFrames()
    {
        const byte start = FrameCodec.InboundDelimiter;
        byte[] input = [
            0x12, 0x34, start, 0xff, 0xff, // noise and an oversized frame
            start, 3, 0, 1, start, 2,      // delimiter inside a payload
            start, 0, 0,                   // empty payload
            start, 1, 0, 3,                // another frame
            start, 2, 0, 4                 // incomplete tail
        ];
        for (var split = 0; split <= input.Length; split++)
        {
            var decoder = new FrameDecoder(maxFrame: 3);
            var first = decoder.Decode(input.AsSpan(0, split));
            var second = decoder.Decode(input.AsSpan(split));
            var tail = decoder.Decode([5]);
            Assert.Collection(first.Concat(second).Concat(tail),
                frame => Assert.Equal(new byte[] { 1, start, 2 }, frame),
                Assert.Empty,
                frame => Assert.Equal(new byte[] { 3 }, frame),
                frame => Assert.Equal(new byte[] { 4, 5 }, frame));
        }
    }

    [Fact]
    public void DecoderOwnsFrameBytesAndResetDiscardsPartialInput()
    {
        var decoder = new FrameDecoder(FrameCodec.OutboundDelimiter);
        var payload = Enumerable.Range(0, 257).Select(i => (byte)i).ToArray();
        var wire = FrameCodec.Encode(payload);
        Assert.Empty(decoder.Decode(wire.AsSpan(0, 7)));
        decoder.Reset();
        foreach (var b in wire[..^1]) Assert.Empty(decoder.Decode([b]));
        var split = Assert.Single(decoder.Decode(wire.AsSpan(wire.Length - 1)));
        var whole = Assert.Single(decoder.Decode(wire));
        Array.Clear(wire);
        Assert.Equal(payload, split);
        Assert.Equal(payload, whole);
    }

    [Fact]
    public void RxLogOwnsPayloadAndUsesFirstEightHashBytes()
    {
        byte[] frame = [(byte)ResponseCode.LogData, 4, 0xBA, 0x15, 0, 97, 98, 99];
        var log = Assert.IsType<MeshEvent.RxLogData>(PacketParser.Parse(frame)).Info;
        Array.Clear(frame);
        Assert.Equal(new byte[] { 0x15, 0, 97, 98, 99 }, log.RawPayload);
        Assert.Equal("ba7816bf8f01cfea", log.PacketHash);
        var fragment = Assert.IsType<MeshEvent.LogData>(PacketParser.Parse([(byte)ResponseCode.LogData, 7]));
        Assert.Null(fragment.Info.Snr);
        Assert.Equal(new byte[] { 7 }, fragment.Info.Payload);
    }

    [Fact]
    public void InvalidUtf8EndsContactNameButMessagesKeepTheRemainingText()
    {
        byte[] body = [.. "Québec"u8, 0xf0, 0x80, 0xff, .. " Montréal"u8];
        var contact = ParserTests.ContactPayload(new byte[32], "", pathLen: 0x82, path: [1, 2, 3, 4, 5, 6]);
        body.CopyTo(contact, 99);
        var parsed = Assert.IsType<MeshContact>(Parsers.ParseContactData(contact));
        Assert.Equal("Québec", parsed.AdvertisedName);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, parsed.OutPath);
        var direct = Assert.IsType<MeshEvent.ContactMessageReceived>(
            Parsers.ParseContactMessage([.. new byte[12], .. body], v3: false));
        var channel = Assert.IsType<MeshEvent.ChannelMessageReceived>(
            Parsers.ParseChannelMessage([.. new byte[10], .. body], v3: true));
        Assert.Equal(Encoding.UTF8.GetString(body), direct.Message.Text);
        Assert.Equal(direct.Message.Text, channel.Message.Text);
    }

    [Fact]
    public void Utf8PrefixHonoursWholeGraphemesAndByteBudgets()
    {
        const string label = "A🇨🇦e\u0301";
        Assert.Equal("A", label.Utf8Prefix(8));
        Assert.Equal("A🇨🇦", label.Utf8Prefix(9));
        Assert.Equal("A🇨🇦", label.Utf8Prefix(11));
        Assert.Equal(label, label.Utf8Prefix(12));
    }

    [Fact]
    public void DispatchRefreshesListenersAndCountsOnlyEvictions()
    {
        var bus = new EventDispatcher();
        using var first = bus.Subscribe(capacity: 1);
        bus.Dispatch(new MeshEvent.MessagesWaiting());
        using var second = bus.Subscribe(e => e is MeshEvent.NoMoreMessages, capacity: 1);
        var last = new MeshEvent.NoMoreMessages();
        bus.Dispatch(last);
        Assert.Equal(1, bus.DroppedEventCount);
        Assert.True(first.Reader.TryRead(out var received));
        Assert.Same(last, received);
        Assert.True(second.Reader.TryRead(out _));
        first.Dispose();
        bus.Dispatch(new MeshEvent.MessagesWaiting());
        Assert.False(second.Reader.TryRead(out _));
        bus.FinishAll();
        Assert.True(second.Reader.Completion.IsCompletedSuccessfully);
        Assert.Equal(0, bus.SubscriberCount);
        Assert.Equal(1, bus.DroppedEventCount);
    }
}
