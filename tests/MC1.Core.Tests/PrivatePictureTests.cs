using System.Buffers.Binary;
using System.Buffers.Text;
using System.Text.Json;
using System.Threading.Channels;
using MC1.Core.Sstv;
using Xunit;

namespace MC1.Core.Tests;

public sealed class PrivatePictureTests
{
    private sealed class Recorder<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];
        public void Report(T value) => Items.Add(value);
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short)]
    [InlineData(PrivatePacketMode.Binary)]
    public void NativeAndPortableProvidersAuthenticateBothWays(PrivatePacketMode mode)
    {
        using var native = new S5Link(mode);
        using var portable = new S5Link(mode, usePortable: true);
        using var mismatch = new S5Link(mode == PrivatePacketMode.Short ? PrivatePacketMode.Binary : PrivatePacketMode.Short);
        Assert.False(mismatch.Pair(native.Ping, true));
        Assert.True(portable.Pair(native.Ping, true));
        Assert.True(native.Pair(portable.Reply!, false));
        Assert.Equal(native.Code, portable.Code);
        Assert.Equal(native.ChannelKey, portable.ChannelKey);
        bool binary = mode == PrivatePacketMode.Binary;
        foreach (var (tx, rx) in new[] { (native, portable), (portable, native) })
        {
            byte[] part = [(byte)'F', 0, 1, 0, 0, .. new byte[mode.ChunkSize()]];
            var wire = tx.Seal(part);
            Assert.Null(rx.Open(wire, !binary));
            var damaged = (byte[])wire.Clone();
            damaged[^1] ^= 1;
            Assert.Null(rx.Open(damaged, binary));
            Assert.Equal(part, rx.Open(wire, binary));
            Assert.Null(rx.Open(wire, binary));
            Assert.Equal(part, rx.Open(tx.Seal(part), binary));
            byte[] ctrl = [(byte)'C', 0, 1];
            Assert.Equal(ctrl, rx.Open(tx.Seal(ctrl), false));
        }
    }

    // A nil entry represents a deterministic radio timeout, never real RF.
    private sealed class Radio : IS5Station
    {
        private readonly Channel<S5Packet?> _in = Channel.CreateUnbounded<S5Packet?>();
        public TimeSpan Gap => TimeSpan.FromSeconds(7);
        public byte[]? Key { get; private set; }
        public List<S5Packet> Sent { get; } = [];
        public Action<S5Packet>? Forward { get; set; }
        public Task InstallAsync(byte[] key, CancellationToken ct) { Key = [.. key]; return Task.CompletedTask; }
        public Task SendAsync(S5Packet message, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Sent.Add(message);
            Forward?.Invoke(message);
            return Task.CompletedTask;
        }
        public void Inject(S5Packet? packet) => _in.Writer.TryWrite(packet);
        public async Task<S5Packet> ReadAsync(CancellationToken ct) =>
            await _in.Reader.ReadAsync(ct) ?? throw new TimeoutException();
    }

    private static SstvImage Picture(int length = 4240)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "mcb1-vectors.json")));
        var original = Convert.FromHexString(fixture.RootElement.GetProperty("webp").GetString()!);
        // Add a legal RIFF chunk to the synthetic fixture so Short needs 177 packets.
        var bytes = new byte[length];
        original.CopyTo(bytes, 0);
        int n = original.Length;
        "TEST"u8.CopyTo(bytes.AsSpan(n));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(n + 4), length - n - 8);
        for (int i = n + 8; i < length; i++) bytes[i] = (byte)i;
        Assert.True(SstvWire.ValidImage(bytes, 16, 16, 65535));
        return new(bytes, 16, 16);
    }

    private static Task<bool> Approve(string title, string detail) => Task.FromResult(true);

    [Theory]
    [InlineData(PrivatePacketMode.Short)]
    [InlineData(PrivatePacketMode.Binary)]
    public async Task LostWindowConfirmationAt40Of177RecoversOnSameApprovedSession(PrivatePacketMode mode)
    {
        var tx = new Radio();
        var rx = new Radio();
        var picture = Picture(mode == PrivatePacketMode.Short ? 4240 : 22600);
        int bitmaps = 0, offers = 0, grants = 0, resumeGrants = 0, prompts = 0;
        var statuses = new Recorder<string>();
        var outbound = new Recorder<double>();
        var inbound = new Recorder<double>();
        var txCounts = new List<(int, int)>();
        var rxCounts = new List<(int, int)>();
        var counters = new HashSet<uint>();
        tx.Forward = p =>
        {
            if (!p.Discovery)
            {
                if (mode == PrivatePacketMode.Short) Assert.Null(p.Data);
                var sealedFrame = p.Data ?? Base64Url.DecodeFromChars(p.Text!);
                Assert.True(counters.Add(BinaryPrimitives.ReadUInt32BigEndian(sealedFrame)));
                if (p.Text?.Length == 80) offers++;
            }
            rx.Inject(p);
        };
        rx.Forward = p =>
        {
            if (p.Text?.Length == 26 && ++grants == 1 && mode == PrivatePacketMode.Binary)
            {
                // Simulate three queued offers while the receiver considers
                // the prompt. Those must not consume later transfer recovery.
                tx.Inject(null); tx.Inject(null); tx.Inject(null);
                return;
            }
            if (p.Text?.Length == 28) resumeGrants++;
            if (p.Text?.Length == 31 && ++bitmaps is >= 5 and <= 9)
            {
                // Drop B on 32..39 plus 4 repeated confirmations. Expire
                // the first 15s backoff without waiting on a real clock.
                tx.Inject(null);
                if (bitmaps == 9) tx.Inject(null);
                return;
            }
            tx.Inject(p);
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var receiving = new S5Exchange(rx, (_, _) => { prompts++; return Task.FromResult(true); },
            new Recorder<string>(), mode, inbound, packetProgress: (n, max) => rxCounts.Add((n, max))).RunAsync(null, stop.Token);
        await new S5Exchange(tx, Approve, statuses, mode, outbound,
            packetProgress: (n, max) => txCounts.Add((n, max))).RunAsync(picture, stop.Token);
        rx.Inject(null); // End receipt grace.
        var result = await receiving;
        Assert.Equal(picture.Bytes, result.Image!.Bytes);
        Assert.Equal(tx.Key, rx.Key);
        Assert.Equal(2, prompts);
        Assert.Equal(mode == PrivatePacketMode.Short ? 1 : 5, offers);
        Assert.Equal(mode == PrivatePacketMode.Short ? 3 : 6, grants); // W, A, C plus repeated A on S5
        Assert.Equal(mode == PrivatePacketMode.Short ? 0 : 1, resumeGrants);
        Assert.Contains(statuses.Items, text => text.Contains("40") && text.Contains("177") && text.Contains("1/3"));
        Assert.Contains((40, 177), txCounts);
        Assert.Contains((40, 177), rxCounts);
        Assert.Equal((177, 177), txCounts.Last());
        Assert.Equal((177, 177), rxCounts.Last());
        Assert.Equal(100, inbound.Items.Last());
        Assert.Equal(100, outbound.Items.Last());
        Assert.All(outbound.Items.SkipLast(1), percent => Assert.True(percent < 100));
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short)]
    [InlineData(PrivatePacketMode.Binary)]
    public async Task DroppedPayloadAndReceiptRepairedWithoutSecondPicture(PrivatePacketMode mode)
    {
        var tx = new Radio();
        var rx = new Radio();
        int counter = 0, controls = 0, arrivals = 0;
        tx.Forward = p =>
        {
            if ((p.Data != null || p.Text?.Length == 60) && ++counter == 3) return;
            rx.Inject(p);
            if (counter == 8) tx.Inject(null);
        };
        rx.Forward = p =>
        {
            if (p.Text?.Length == 26 && ++controls == 3) { tx.Inject(null); return; }
            tx.Inject(p);
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var picture = Picture(2980);
        var receiving = new S5Exchange(rx, Approve, new Recorder<string>(), mode,
            received: (_, _, _) => arrivals++).RunAsync(null, stop.Token);
        await new S5Exchange(tx, Approve, new Recorder<string>(), mode).RunAsync(picture, stop.Token);
        rx.Inject(null);
        var result = await receiving;
        Assert.Equal(picture.Bytes, result.Image!.Bytes);
        Assert.Equal(4, controls);
        Assert.Equal(1, result.Repairs);
        Assert.Equal(1, arrivals);
    }

    [Fact]
    public async Task SilentReceiverNeverRepliesUntilInvitedAndApproved()
    {
        using var sender = new S5Link(PrivatePacketMode.Short);
        var radio = new Radio();
        var exchange = new S5Exchange(radio, (_, _) => Task.FromResult(false), new Recorder<string>(), PrivatePacketMode.Short);
        radio.Inject(new(sender.Ping, null, "Test", true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exchange.RunAsync(null, default));
        Assert.Null(radio.Key);
        Assert.Empty(radio.Sent);
    }

    [Fact]
    public async Task PairedShortRejectsExtendedGrantAndTimesOutWithoutSendingData()
    {
        using var receiver = new S5Link(PrivatePacketMode.Short);
        var radio = new Radio();
        radio.Forward = packet =>
        {
            if (packet.Discovery)
            {
                Assert.True(receiver.Pair(packet.Text!, true));
                radio.Inject(new(receiver.Reply, null, "Test", true));
                return;
            }
            byte[] offer = receiver.Open(Base64Url.DecodeFromChars(packet.Text!), false)!;
            Assert.Equal('O', (char)offer[0]);
            radio.Inject(new(Base64Url.EncodeToString(receiver.Seal([(byte)'A', offer[1], offer[2], 0, 8])), null));
            radio.Inject(null);
        };
        await Assert.ThrowsAsync<TimeoutException>(() =>
            new S5Exchange(radio, Approve, new Recorder<string>(), PrivatePacketMode.Short).RunAsync(Picture(), default));
        Assert.Equal(6, radio.Sent.Count);
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short, false, false)]
    [InlineData(PrivatePacketMode.Binary, false, false)]
    [InlineData(PrivatePacketMode.Short, true, false)]
    [InlineData(PrivatePacketMode.Binary, true, false)]
    [InlineData(PrivatePacketMode.Short, false, true)]
    [InlineData(PrivatePacketMode.Binary, false, true)]
    public async Task OutageIsBoundedAndStoppable(PrivatePacketMode mode, bool late, bool cancel)
    {
        var tx = new Radio();
        var rx = new Radio();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        int bitmaps = 0, losses = 0;
        tx.Forward = rx.Inject;
        rx.Forward = p =>
        {
            if (bitmaps < 5 && p.Text?.Length == 31) bitmaps++;
            if (bitmaps == 5 && (!late || losses < 5))
            {
                // Timeout, then let an authenticated response arrive in
                // place of the timeout for the first recovery delay.
                tx.Inject(null);
                if (++losses == 5 && late) tx.Inject(p);
                else if (losses >= 5 && !cancel) tx.Inject(null);
                return;
            }
            tx.Inject(p);
        };
        var reports = new Recorder<string>();
        int cancelledAt = 0;
        var sender = new S5Exchange(tx, Approve, new InlineReport(message =>
        {
            reports.Report(message);
            if (cancel && message.Contains("1/3"))
            {
                cancelledAt = tx.Sent.Count;
                stop.Cancel();
            }
        }), mode);
        var receiving = new S5Exchange(rx, Approve, new Recorder<string>(), mode).RunAsync(null, stop.Token);
        var picture = Picture(mode == PrivatePacketMode.Short ? 4240 : 22600);
        var sending = sender.RunAsync(picture, stop.Token);
        if (late)
        {
            await sending;
            rx.Inject(null);
            Assert.Equal(picture.Bytes, (await receiving).Image!.Bytes);
            Assert.Equal(5, losses);
        }
        else
        {
            if (cancel)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
                Assert.True(cancelledAt > 0);
                Assert.Equal(cancelledAt, tx.Sent.Count);
            }
            else
            {
                var ex = await Assert.ThrowsAsync<TimeoutException>(() => sending);
                Assert.Contains("40", ex.Message);
                Assert.Contains("177", ex.Message);
                Assert.Equal(8, losses); // initial B + 4 normal + 3 recovery probes
                stop.Cancel();
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiving);
        }
        Assert.Contains(reports.Items, text => text.Contains("1/3") && text.Contains("40"));
        Assert.Single(tx.Sent, p => p.Discovery);
        int offers = mode == PrivatePacketMode.Binary && !cancel && !late ? 4 : 1;
        Assert.Equal(offers, tx.Sent.Count(p => p.Text?.Length == 80));
        if (mode == PrivatePacketMode.Short) Assert.All(tx.Sent, p => Assert.Null(p.Data));
    }

    private sealed class InlineReport(Action<string> callback) : IProgress<string>
    {
        public void Report(string value) => callback(value);
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short)]
    [InlineData(PrivatePacketMode.Binary)]
    public async Task LateFinalReceiptOnlyCompletesAlreadySentPicture(PrivatePacketMode mode)
    {
        var tx = new Radio();
        var rx = new Radio();
        var picture = Picture(1192);
        int controls = 0, lost = 0;
        S5Packet? receipt = null;
        tx.Forward = p =>
        {
            if (receipt == null) { rx.Inject(p); return; }
            tx.Inject(null);
            if (++lost == 4) tx.Inject(receipt);
        };
        rx.Forward = p =>
        {
            if (p.Text?.Length == 26 && ++controls == 3)
            {
                receipt = p;
                tx.Inject(null);
            }
            else tx.Inject(p);
        };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var receiving = new S5Exchange(rx, Approve, new Recorder<string>(), mode).RunAsync(null, stop.Token);
        var status = new Recorder<string>();
        await new S5Exchange(tx, Approve, status, mode).RunAsync(picture, stop.Token);
        rx.Inject(null);
        Assert.Equal(picture.Bytes, (await receiving).Image!.Bytes);
        Assert.Equal(4, lost);
        Assert.Contains(status.Items, line => line.Contains("1/3"));
        Assert.Single(tx.Sent, p => p.Text?.Length == 80);
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short, false)]
    [InlineData(PrivatePacketMode.Binary, false)]
    [InlineData(PrivatePacketMode.Short, true)]
    [InlineData(PrivatePacketMode.Binary, true)]
    public async Task ReceiveWatchdogAcceptsOnlyTheSameImageOrExpires(PrivatePacketMode mode, bool resume)
    {
        var tx = new Radio();
        var rx = new Radio();
        int count = 0;
        tx.Forward = p =>
        {
            if ((p.Data != null || p.Text?.Length == 60) && ++count == 4)
            {
                rx.Inject(null);
                if (!resume) rx.Inject(null);
            }
            rx.Inject(p);
        };
        rx.Forward = tx.Inject;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var picture = Picture();
        var status = new Recorder<string>();
        var receiving = new S5Exchange(rx, Approve, status, mode).RunAsync(null, stop.Token);
        var sending = new S5Exchange(tx, Approve, new Recorder<string>(), mode).RunAsync(picture, stop.Token);
        if (resume)
        {
            await sending;
            rx.Inject(null);
            Assert.Equal(picture.Bytes, (await receiving).Image!.Bytes);
        }
        else
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(() => receiving);
            Assert.Contains("3", error.Message);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        }
        Assert.Contains(status.Items, line => line.Contains("3") && line.Contains(mode == PrivatePacketMode.Short ? "177" : "34"));
        Assert.Single(tx.Sent, p => p.Discovery);
    }

    [Theory]
    [InlineData(PrivatePacketMode.Short, false)]
    [InlineData(PrivatePacketMode.Binary, false)]
    [InlineData(PrivatePacketMode.Short, true)]
    [InlineData(PrivatePacketMode.Binary, true)]
    public async Task PaletteRequiresCorrectDigestAndReturnsAuthenticatedOutcome(PrivatePacketMode mode, bool damaged)
    {
        using var partner = new S5Link(mode);
        var radio = new Radio();
        byte[] palette = [0xf8, 0, 0x07, 0xe0, 0, 0x1f, 0xff, 0xff, .. Enumerable.Repeat((byte)0x1b, 40)];
        int count = mode == PrivatePacketMode.Short ? 2 : 1;
        var outcomes = new List<byte[]>();

        void Inject(byte[] body)
        {
            var wire = partner.Seal(body);
            radio.Inject(partner.UsesBinary(body[0]) ? new(null, wire) : new(Base64Url.EncodeToString(wire), null));
        }

        radio.Forward = p =>
        {
            if (p.Discovery)
            {
                Assert.True(partner.Pair(p.Text!, false));
                var digest = System.Security.Cryptography.SHA256.HashData(palette);
                if (damaged) digest[0] ^= 1;
                Inject([(byte)'O', 0, (byte)partner.FirstId, 0, 16, 0, 10, 0, 48, 0, (byte)count,
                    (byte)(count == 2 ? 152 : 129), .. digest]);
                return;
            }
            var body = partner.Open(Base64Url.DecodeFromChars(p.Text!), false)!;
            Assert.Equal(partner.FirstId, SstvWire.Read(body.AsSpan(1)));
            if (body[0] == 'W') return;
            if (body[0] == 'A')
            {
                if (count == 2) Inject([(byte)'D', 0, (byte)partner.FirstId, 0, 0, ..palette[..24]]);
                Inject([(byte)'F', 0, (byte)partner.FirstId, 0, (byte)(count - 1), ..palette[(count == 2 ? 24 : 0)..]]);
                return;
            }
            outcomes.Add(body);
            radio.Inject(null);
        };
        radio.Inject(new(partner.Ping, null, "Peer", true));
        int arrivals = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var receive = new S5Exchange(radio, Approve, new Recorder<string>(), mode,
            received: (_, _, _) => arrivals++).RunAsync(null, stop.Token);
        if (damaged)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => receive);
            Assert.Equal(new byte[] { (byte)'X', 0, (byte)partner.FirstId, 2 }, Assert.Single(outcomes));
            Assert.Equal(0, arrivals);
        }
        else
        {
            var image = (await receive).Image;
            Assert.True(image!.IsPalette);
            Assert.Equal(palette, image.Bytes);
            Assert.Equal(new byte[] { (byte)'C', 0, (byte)partner.FirstId }, Assert.Single(outcomes));
            Assert.Equal(1, arrivals);
        }
    }
}
