using System.Buffers.Text;
using System.Security.Cryptography;
using static MC1.Core.Sstv.SstvWire;

namespace MC1.Core.Sstv;

internal sealed record S5Packet(string? Text, byte[]? Data, string Name = "", bool Discovery = false);
internal interface IS5Station
{
    Task InstallAsync(byte[] key, CancellationToken ct);
    Task SendAsync(S5Packet message, CancellationToken ct);
    Task<S5Packet> ReadAsync(CancellationToken ct);
    TimeSpan Gap { get; }
}

// One user-started, one-picture, scoped Binary S5 exchange. No public fallback,
// background discovery, unsolicited acceptance, role changes or file handling.
internal sealed class S5Exchange(IS5Station radio, Func<string, string, Task<bool>> confirm, IProgress<string> status)
{
    private const int Window = 8;
    private static byte[] Frame(char tag, int id, ReadOnlySpan<byte> data = default) =>
        [(byte)tag, (byte)(id >> 8), (byte)id, ..data];

    private static byte[] Data(char tag, int id, int index, ReadOnlySpan<byte> payload) =>
        Frame(tag, id, [(byte)(index >> 8), (byte)index, ..payload]);

    private Task Write(S5Link link, byte[] value, CancellationToken ct)
    {
        byte[] wire = link.Seal(value);
        return radio.SendAsync(value[0] is (byte)'D' or (byte)'F' or (byte)'P'
            ? new(null, wire) : new(Base64Url.EncodeToString(wire), null), ct);
    }

    private async Task<byte[]> ReadFrame(S5Link link, TimeSpan timeout, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var msg = await radio.ReadAsync(deadline.Token).ConfigureAwait(false);
                if (msg.Discovery) continue;
                byte[]? result;
                if (msg.Data != null) result = link.Open(msg.Data, true);
                else
                {
                    if (msg.Text is not { Length: >= 26 and <= 100 } text || !Base64Url.IsValid(text)) continue;
                    result = link.Open(Base64Url.DecodeFromChars(text), false);
                }
                if (result == null) continue;
                if (result[0] is (byte)'U' or (byte)'X') throw new InvalidOperationException(L.T("The other station ended the transfer."));
                return result;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException(L.T("No private response. Try again.")); }
    }

    public async Task<(SstvImage? Image, string Peer, int Repairs)> RunAsync(SstvImage? picture, CancellationToken ct)
    {
        using var link = new S5Link();
        bool receiving = picture == null;
        if (!receiving) await radio.SendAsync(new(link.Ping, null, Discovery: true), ct).ConfigureAwait(false);
        status.Report(L.T("Waiting for a Binary S5 station…"));
        using var search = CancellationTokenSource.CreateLinkedTokenSource(ct);
        search.CancelAfter(TimeSpan.FromMinutes(2));
        S5Packet found;
        do { found = await radio.ReadAsync(search.Token).ConfigureAwait(false); }
        while (!found.Discovery || found.Text == null || !link.Pair(found.Text, receiving));
        var peer = Label(found.Name);
        ct.ThrowIfCancellationRequested();
        if (receiving && !await confirm(L.T("Reply to this station?"), L.F("{0} · Reserve an empty slot and answer on #sstv.", peer)))
            throw new OperationCanceledException();
        await radio.InstallAsync(link.ChannelKey, ct).ConfigureAwait(false);
        status.Report(L.F("{0} · Compare code {1}", peer, link.Code));
        var prompt = L.F("{0} · Compare code {1} with the other station before continuing.", peer, link.Code);
        if (receiving)
        {
            await radio.SendAsync(new(link.Reply, null, Discovery: true), ct).ConfigureAwait(false);
            var offer = await ReadFrame(link, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
            if (offer.Length != 44 || offer[0] != 'O' || offer[11] != 128)
                throw new InvalidDataException(L.T("Only Binary S5 WebP pictures are supported."));
            int id = Read(offer.AsSpan(1)), width = Read(offer.AsSpan(3)), height = Read(offer.AsSpan(5));
            int size = Read(offer.AsSpan(7)), count = Read(offer.AsSpan(9));
            if (id == 0 || id % 2 == link.FirstId % 2 || size < 26 || count != (size + 127) / 128 ||
                width is < 1 or > 1024 || height is < 1 or > 1024) throw new InvalidDataException(L.T("Invalid picture offer."));
            // The operator already authorized the S5 reply. W tells the sender
            // to stop retrying its offer while the user compares the pairing code.
            await Write(link, Frame('W', id), ct).ConfigureAwait(false);
            if (!await confirm(L.T("Accept one private picture?"), prompt + "\n" +
                L.F("{0} × {1} · {2} bytes. Allow delivery acknowledgements for this picture.", width, height, size)))
                throw new OperationCanceledException();
            await Write(link, Frame('A', id), ct).ConfigureAwait(false);
            return await ReceiveImage(link, peer, offer, id, width, height, size, count, ct).ConfigureAwait(false);
        }
        if (!await confirm(L.T("Offer this picture privately?"), prompt)) throw new OperationCanceledException();
        await SendImage(link, picture!, ct).ConfigureAwait(false);
        return (null, peer, 0);
    }

    private TimeSpan ResponseTime => TimeSpan.FromSeconds(Math.Max(16, radio.Gap.TotalSeconds * 4));

    private async Task SendImage(S5Link link, SstvImage pic, CancellationToken ct)
    {
        int id = link.FirstId, count = (pic.Bytes.Length + 127) / 128;
        var offer = Frame('O', id, new byte[41]);
        Put(offer.AsSpan(3), pic.Width); Put(offer.AsSpan(5), pic.Height);
        Put(offer.AsSpan(7), pic.Bytes.Length); Put(offer.AsSpan(9), count);
        offer[11] = 128;
        SHA256.HashData(pic.Bytes, offer.AsSpan(12));
        status.Report(L.T("Waiting for permission…"));
        await Write(link, offer, ct).ConfigureAwait(false);
        while (true)
        {
            var reply = await ReadFrame(link, TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
            if (Read(reply.AsSpan(1)) == id && reply[0] == 'A' && reply.Length is 3 or 5) break;
        }
        for (int start = 0; start < count; start += Window)
        {
            int end = Math.Min(start + Window, count), mask = (1 << (end-start)) - 1;
            var parity = new byte[128];
            for (int k = start * 128; k < Math.Min(end * 128, pic.Bytes.Length); k++) parity[k % 128] ^= pic.Bytes[k];
            for (int round = 0; ; round++)
            {
                if (round > 4) throw new TimeoutException(L.T("Private repair limit reached."));
                var indices = Enumerable.Range(start, end-start).Where(i => (mask & (1 << (i-start))) != 0).ToArray();
                foreach (int i in indices)
                {
                    status.Report(L.F("Sending · {0} of {1}", i+1, count));
                    var part = pic.Bytes.AsMemory(i*128, Math.Min(128, pic.Bytes.Length-i*128));
                    await Write(link, Data(i == indices[^1] ? 'F' : 'D', id, i, part.Span), ct).ConfigureAwait(false);
                }
                if (mask == 0) await Write(link, Data('P', id, start, parity), ct).ConfigureAwait(false);
                byte[] ack;
                try { ack = await ReadFrame(link, ResponseTime, ct).ConfigureAwait(false); }
                catch (TimeoutException) { mask = 0; continue; }
                mask = 0;
                if (Read(ack.AsSpan(1)) != id) continue;
                if (ack[0] == 'C' && ack.Length == 3 && end == count) return;
                if (ack[0] != 'B' || ack.Length != 7 || Read(ack.AsSpan(3)) != start) continue;
                int missing = Read(ack.AsSpan(5));
                if (missing >= 1 << (end-start)) continue;
                if (missing == 0 && end < count) break;
                mask = missing;
            }
        }
        throw new InvalidDataException();
    }

    private async Task<(SstvImage?, string, int)> ReceiveImage(S5Link link, string peer, byte[] offer,
        int id, int width, int height, int size, int count, CancellationToken ct)
    {
        var parts = new byte[count][];
        int done = 0, start = 0, repaired = 0;
        while (done < count)
        {
            var frame = await ReadFrame(link, TimeSpan.FromSeconds(Math.Max(90, 12*radio.Gap.TotalSeconds)), ct).ConfigureAwait(false);
            if (Read(frame.AsSpan(1)) != id) continue;
            if (done == 0 && frame.SequenceEqual(offer)) { await Write(link, Frame('A',id), ct).ConfigureAwait(false); continue; }
            if (frame.Length < 6) continue;
            char kind = (char)frame[0];
            int index = Read(frame.AsSpan(3));
            int end = Math.Min(count, start + Window);
            if (kind == 'P' && frame.Length == 133 && index % Window == 0 && index < start)
            {
                await Write(link, Data('B', id, index, [0,0]), ct).ConfigureAwait(false); continue;
            }
            if (index < start || index >= end) continue;
            if (kind is 'D' or 'F')
            {
                if (frame.Length != 5 + Math.Min(128, size - index * 128)) continue;
                if (parts[index] == null) { parts[index] = frame[5..]; done++; }
                status.Report(L.F("Receiving · {0} of {1}", done, count));
                if (done == count) break;
                if (kind == 'D') continue;
            }
            else if (kind != 'P' || index != start || frame.Length != 133) continue;
            int[] gaps = Enumerable.Range(start,end-start).Where(i => parts[i] == null).ToArray();
            if (gaps.Length == 1)
            {
                if (kind != 'P') continue;
                var repair = frame[5..];
                for (int i = start; i < end; i++)
                    if (parts[i] is { } part) for (int j=0; j<part.Length; j++) repair[j] ^= part[j];
                int target = gaps[0];
                parts[target] = repair[..Math.Min(128,size-target*128)];
                repaired++; done++; gaps = [];
                if (done == count) break;
            }
            int mask = gaps.Sum(i => 1 << (i - start));
            await Write(link, Data('B', id, start, [0,(byte)mask]), ct).ConfigureAwait(false);
            if (mask == 0) start = end;
        }
        var data = parts.SelectMany(p => p).ToArray();
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(offer.AsSpan(12)) ||
            !ValidImage(data, width, height, 65535)) throw new InvalidDataException(L.T("Private picture verification failed."));
        await Write(link, Frame('C', id), ct).ConfigureAwait(false);
        // Lost receipts cause another authenticated parity poll. Keep this one
        // consented session open briefly and acknowledge at most one fresh poll.
        status.Report(L.T("Verified. Listening for a repeat receipt request…"));
        var grace = TimeSpan.FromSeconds(Math.Max(1, radio.Gap.TotalSeconds * 6));
        using var final = CancellationTokenSource.CreateLinkedTokenSource(ct);
        final.CancelAfter(grace);
        try
        {
            while (!final.IsCancellationRequested)
            {
                var repeat = await ReadFrame(link, grace, final.Token).ConfigureAwait(false);
                if (Read(repeat.AsSpan(1)) == id && (repeat[0] is (byte)'P' or (byte)'F') &&
                    repeat.Length > 5 && Read(repeat.AsSpan(3)) < count)
                {
                    await Write(link, Frame('C', id), final.Token).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or System.Threading.Channels.ChannelClosedException)
        { /* The first receipt was submitted and the picture is already verified. */ }
        return (new SstvImage(data, width, height), peer, repaired);
    }
}
