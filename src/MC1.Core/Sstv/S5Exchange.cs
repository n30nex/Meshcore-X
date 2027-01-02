using System.Buffers.Text;
using System.Security.Cryptography;
using static MC1.Core.Sstv.SstvWire;

namespace MC1.Core.Sstv;

internal sealed record S5Packet(string? Text, byte[]? Data, string Name = "", bool Discovery = false,
    byte Path = 255, double Snr = 0);
internal interface IS5Station
{
    Task InstallAsync(byte[] key, CancellationToken ct);
    Task SendAsync(S5Packet message, CancellationToken ct);
    Task<S5Packet> ReadAsync(CancellationToken ct);
    TimeSpan Gap { get; }
    void Accepted(S5Packet message) { }
}

// One explicit, scoped picture per session. Short (S4) is text throughout.
// Binary (S5) uses datagrams for image payloads only. Never negotiate a
// different route, carrier, transfer or recipient if a response is lost.
internal sealed class S5Exchange(IS5Station radio, Func<string, string, Task<bool>> confirm, IProgress<string> status,
    PrivatePacketMode mode = PrivatePacketMode.Binary, IProgress<double>? progress = null,
    Action<SstvImage, string, int>? received = null, IProgress<TimeSpan>? waiting = null,
    Action<int, int>? packetProgress = null)
{
    private const int Window = 8, Retries = 4;
    private static readonly int[] BackoffSeconds = [15, 45, 120];
    private int Chunk => mode.ChunkSize();
    private bool Binary => mode == PrivatePacketMode.Binary;
    private TimeSpan ResponseTime => TimeSpan.FromSeconds(Math.Max(16, radio.Gap.TotalSeconds * 4));
    private TimeSpan HumanTime => TimeSpan.FromSeconds(Math.Max(240, radio.Gap.TotalSeconds * 10));
    private TimeSpan RecoveryTime => TimeSpan.FromSeconds(Math.Max(600, radio.Gap.TotalSeconds * 60));

    private static byte[] Frame(char tag, int id, ReadOnlySpan<byte> data = default) =>
        [(byte)tag, (byte)(id >> 8), (byte)id, ..data];

    private static byte[] Data(char tag, int id, int index, ReadOnlySpan<byte> payload = default) =>
        Frame(tag, id, [(byte)(index >> 8), (byte)index, ..payload]);

    private Task Write(S5Link link, byte[] value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Always seal anew, even when polling with the same parity or offer.
        byte[] wire = link.Seal(value);
        return radio.SendAsync(link.UsesBinary(value[0])
            ? new(null, wire) : new(Base64Url.EncodeToString(wire), null), ct);
    }

    private async Task<S5Packet> Discover(S5Link link, bool receiving, CancellationToken ct)
    {
        status.Report(Binary ? L.T("Waiting for a Binary S5 station…") : L.T("Waiting for a Short S4 station…"));
        for (int attempt = 0; attempt < (receiving ? 1 : Retries); attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!receiving) await radio.SendAsync(new(link.Ping, null, Discovery: true), ct).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var interval = receiving ? HumanTime : ResponseTime;
            deadline.CancelAfter(interval);
            waiting?.Report(interval);
            try
            {
                while (true)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var found = await radio.ReadAsync(deadline.Token).ConfigureAwait(false);
                    if (found is { Discovery: true, Text: { } text } && link.Pair(text, receiving)) return found;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
            catch (TimeoutException) { }
            finally { waiting?.Report(TimeSpan.Zero); }
        }
        throw new TimeoutException(L.T("No matching station. Check that both radios use the same region and packet mode, then start Receive first."));
    }

    // Ignore unrelated, late or malformed frames without consuming retries
    // or extending a wait. Only this transaction can make progress.
    private async Task<byte[]?> Wait(S5Link link, int id, TimeSpan timeout, Func<byte[], bool> accept,
        CancellationToken ct, string? invitation = null, bool completed = false)
    {
        waiting?.Report(timeout);
        try { return await ReadExpected(link, id, timeout, accept, ct, invitation, completed).ConfigureAwait(false); }
        finally { waiting?.Report(TimeSpan.Zero); }
    }

    private async Task<byte[]?> ReadExpected(S5Link link, int id, TimeSpan timeout, Func<byte[], bool> accept,
        CancellationToken ct, string? invitation, bool completed)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        int replies = 0;
        while (true)
        {
            S5Packet msg;
            try
            {
                deadline.Token.ThrowIfCancellationRequested();
                msg = await radio.ReadAsync(deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
            catch (TimeoutException) { return null; }

            if (msg.Discovery)
            {
                if (invitation != null && msg.Text == invitation && ++replies < Retries)
                    await radio.SendAsync(new(link.Reply, null, Discovery: true), ct).ConfigureAwait(false);
                continue;
            }
            byte[]? frame;
            if (msg.Data != null) frame = link.Open(msg.Data, true);
            else
            {
                if (msg.Text is not { Length: >= 26 and <= 100 } text || !Base64Url.IsValid(text)) continue;
                frame = link.Open(Base64Url.DecodeFromChars(text), false);
            }
            if (frame == null) continue;
            if (frame is [(byte)'U', 0, 0])
            {
                if (completed) return null;
                throw new InvalidOperationException(L.T("The other station disconnected."));
            }
            if (id != 0 && Read(frame.AsSpan(1)) != id) continue;
            if (id != 0 && frame is [(byte)'X', _, _, var reason] && reason <= (Binary ? 3 : 2))
                throw new InvalidOperationException(reason switch
                {
                    1 => L.T("The other station declined this picture."),
                    2 => L.T("The other station reported a transfer error."),
                    3 => L.T("The other station paused. Start a new session to try again."),
                    _ => L.T("The other station ended the transfer.")
                });
            if (accept(frame)) { radio.Accepted(msg); return frame; }
        }
    }

    private async Task<bool> Consent(string title, string prompt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        waiting?.Report(HumanTime);
        try { return await confirm(title, prompt).WaitAsync(HumanTime, ct).ConfigureAwait(false); }
        catch (TimeoutException) { throw new TimeoutException(L.T("Confirmation expired. Start a new session.")); }
        finally { waiting?.Report(TimeSpan.Zero); }
    }

    public async Task<(SstvImage? Image, string Peer, int Repairs)> RunAsync(SstvImage? picture, CancellationToken ct)
    {
        using var link = new S5Link(mode);
        bool receiving = picture == null;
        var found = await Discover(link, receiving, ct).ConfigureAwait(false);
        var peer = Label(found.Name);
        if (receiving && !await Consent(L.T("Reply to this station?"),
            L.F("{0} · Reserve an empty slot and answer on #sstv.", peer), ct).ConfigureAwait(false))
            throw new OperationCanceledException();
        await radio.InstallAsync(link.ChannelKey, ct).ConfigureAwait(false);
        status.Report(L.F("{0} · Compare code {1}", peer, link.Code));
        var prompt = L.F("{0} · Compare code {1} with the other station before continuing.", peer, link.Code);
        if (!receiving)
        {
            if (!await Consent(L.T("Offer this picture privately?"), prompt, ct).ConfigureAwait(false))
                throw new OperationCanceledException();
            await SendImage(link, picture!, ct).ConfigureAwait(false);
            progress?.Report(100);
            return (null, peer, 0);
        }

        await radio.SendAsync(new(link.Reply, null, Discovery: true), ct).ConfigureAwait(false);
        var offer = await Wait(link, 0, HumanTime + ResponseTime,
            f => f[0] == 'O' && link.Latest && Read(f.AsSpan(1)) % 2 != link.FirstId % 2 && Read(f.AsSpan(1)) != 0,
            ct, found.Text).ConfigureAwait(false) ??
            throw new TimeoutException(L.T("No picture offered. Check both radios, then start a new session."));
        if (offer.Length != 44) throw new InvalidDataException(L.T("Only one-to-one pictures are supported."));
        int id = Read(offer.AsSpan(1)), width = Read(offer.AsSpan(3)), height = Read(offer.AsSpan(5));
        int size = Read(offer.AsSpan(7)), count = Read(offer.AsSpan(9));
        bool palette = offer[11] == (Binary ? 129 : 152);
        if ((palette ? (width != 16 || height != 10 || size != 48) : offer[11] != Chunk || size < 26) ||
            count != (size + Chunk - 1) / Chunk || width is < 1 or > 1024 || height is < 1 or > 1024)
            throw new InvalidDataException(L.T("Invalid picture offer."));

        // W stops offer retries while the operator compares the pairing code.
        await Write(link, Frame('W', id), ct).ConfigureAwait(false);
        if (!await Consent(L.T("Accept one private picture?"), prompt + "\n" +
            L.F("{0} × {1} · {2} bytes. Allow delivery acknowledgements for this picture.", width, height, size), ct).ConfigureAwait(false))
            throw new OperationCanceledException();
        await Write(link, Frame('A', id), ct).ConfigureAwait(false);
        return await ReceiveImage(link, peer, offer, id, width, height, size, count, palette, ct).ConfigureAwait(false);
    }

    private bool IsAccept(byte[] f, int count)
    {
        if (f[0] != 'A') return false;
        if (f.Length == 3) return true;
        if (!Binary || f.Length != 5) return false;
        int start = Read(f.AsSpan(3));
        return start > 0 && start % Window == 0 && start < count;
    }

    private async Task<int> AskPermission(S5Link link, byte[] offer, int id, int count, CancellationToken ct)
    {
        status.Report(L.T("Waiting for permission…"));
        for (int attempt = 0; attempt <= Retries; attempt++)
        {
            await Write(link, offer, ct).ConfigureAwait(false);
            var response = await Wait(link, id, ResponseTime, f => IsAccept(f, count) ||
                f[0] == 'W' && f.Length == 3, ct).ConfigureAwait(false);
            if (response == null) continue;
            if (response[0] == 'W')
                response = await Wait(link, id, HumanTime + ResponseTime, f => IsAccept(f, count), ct).ConfigureAwait(false);
            if (response == null) break;
            return response.Length == 5 ? Read(response.AsSpan(3)) : 0;
        }
        throw new TimeoutException(L.T("No permission received. Ask the other station to verify the code and accept."));
    }

    private async Task SendImage(S5Link link, SstvImage pic, CancellationToken ct)
    {
        int id = link.FirstId, count = (pic.Bytes.Length + Chunk - 1) / Chunk;
        var offer = Frame('O', id, new byte[41]);
        Put(offer.AsSpan(3), pic.Width); Put(offer.AsSpan(5), pic.Height);
        Put(offer.AsSpan(7), pic.Bytes.Length); Put(offer.AsSpan(9), count);
        offer[11] = (byte)Chunk;
        SHA256.HashData(pic.Bytes, offer.AsSpan(12));

        int start = await AskPermission(link, offer, id, count, ct).ConfigureAwait(false);
        int recoveries = 0;
        while (start < count)
        {
            int end = Math.Min(start + Window, count), mask = (1 << (end - start)) - 1;
            var parity = new byte[Chunk];
            for (int k = start * Chunk; k < Math.Min(end * Chunk, pic.Bytes.Length); k++) parity[k % Chunk] ^= pic.Bytes[k];
            var poll = Data('P', id, start, parity);

            bool IsAck(byte[] f)
            {
                if (f[0] == 'C') return f.Length == 3 && end == count;
                if (f[0] != 'B' || f.Length != 7 || Read(f.AsSpan(3)) != start) return false;
                int missing = Read(f.AsSpan(5));
                return missing < 1 << (end - start) && (missing != 0 || end < count);
            }

            for (int round = 0; ; round++)
            {
                byte[]? ack;
                if (round <= Retries)
                {
                    if (mask == 0)
                    {
                        status.Report(L.F("Checking delivery · {0} of {1} · retry {2}", end, count, round));
                        await Write(link, poll, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        for (int i = start; i < end; i++)
                        {
                            if ((mask & (1 << (i - start))) == 0) continue;
                            bool last = (mask >> (i - start + 1)) == 0;
                            status.Report(L.F("Sending · {0} of {1}", i + 1, count));
                            var part = pic.Bytes.AsMemory(i * Chunk, Math.Min(Chunk, pic.Bytes.Length - i * Chunk));
                            await Write(link, Data(last ? 'F' : 'D', id, i, part.Span), ct).ConfigureAwait(false);
                            if (round == 0)
                            {
                                packetProgress?.Invoke(i + 1, count);
                                progress?.Report(Math.Min(99, 100d * (i + 1) / count));
                            }
                        }
                        status.Report(L.F("Waiting for delivery · {0} of {1}", end, count));
                    }
                    ack = await Wait(link, id, ResponseTime, IsAck, ct).ConfigureAwait(false);
                }
                else
                {
                    if (recoveries == BackoffSeconds.Length)
                        throw new TimeoutException(L.F("No delivery confirmation after packet {0} of {1}. Check the route and start a new session.", end, count));

                    // A late bitmap or receipt still counts during backoff. S4
                    // can only poll the current window. S5 can also re-offer
                    // this exact, accepted picture and resume a complete prefix.
                    var seconds = Math.Max(BackoffSeconds[recoveries++], Math.Ceiling(radio.Gap.TotalSeconds));
                    status.Report(L.F("Link interrupted · {0} of {1} · retry {2}/3", end, count, recoveries));
                    ack = await Wait(link, id, TimeSpan.FromSeconds(seconds), IsAck, ct).ConfigureAwait(false);
                    if (ack == null)
                    {
                        status.Report(L.F("Checking delivery · {0} of {1} · retry {2}", end, count, recoveries));
                        await Write(link, Binary ? offer : poll, ct).ConfigureAwait(false);
                        ack = await Wait(link, id, ResponseTime, f => IsAck(f) || Binary && link.Latest && IsAccept(f, count) &&
                            (f.Length == 3 || Read(f.AsSpan(3)) <= end), ct).ConfigureAwait(false);
                    }
                }

                mask = 0;
                if (ack == null) continue;
                if (ack[0] == 'C') return;
                if (ack[0] == 'A')
                {
                    start = ack.Length == 5 ? Read(ack.AsSpan(3)) : 0;
                    break;
                }
                mask = Read(ack.AsSpan(5));
                if (mask == 0) { start = end; break; }
                // Service an explicit request for missing packets after a
                // successful reconnect. The per-picture recovery cap stays.
                if (round > Retries) round = Retries - 1;
            }
        }
        throw new InvalidDataException();
    }

    private bool IsPart(byte[] frame, int size, int end, out int index)
    {
        index = frame.Length > 5 ? Read(frame.AsSpan(3)) : -1;
        if (index < 0 || index >= end) return false;
        return (char)frame[0] switch
        {
            'P' => index % Window == 0 && frame.Length == 5 + Chunk,
            'D' or 'F' => frame.Length == 5 + Math.Min(Chunk, size - index * Chunk),
            _ => false
        };
    }

    private async Task<(SstvImage?, string, int)> ReceiveImage(S5Link link, string peer, byte[] offer,
        int id, int width, int height, int size, int count, bool palette, CancellationToken ct)
    {
        var parts = new byte[count][];
        int done = 0, start = 0, repaired = 0, resumed = 0, grants = 0;
        byte[]? parity = null;
        var idle = ResponseTime * (Retries + 2);
        while (done < count)
        {
            int end = Math.Min(count, start + Window);
            bool IsRelevant(byte[] f)
            {
                if (f[0] == 'O') return link.Latest && f.AsSpan().SequenceEqual(offer) &&
                    (done == 0 ? grants < Retries : Binary && resumed < BackoffSeconds.Length);
                if (!IsPart(f, size, end, out int i)) return false;
                // Never advance for a duplicate D. A fresh poll or final
                // fragment CAN mean our previous confirmation was lost.
                return f[0] != 'D' || (i >= start && parts[i] == null);
            }

            var frame = await Wait(link, id, done == 0 && grants < Retries ? ResponseTime : idle,
                IsRelevant, ct).ConfigureAwait(false);
            if (frame == null)
            {
                if (done == 0 && grants < Retries)
                {
                    grants++;
                    await Write(link, Frame('A', id), ct).ConfigureAwait(false);
                    continue;
                }
                status.Report(L.F("Link interrupted · {0} of {1} · listening for the same picture", done, count));
                frame = await Wait(link, id, RecoveryTime, IsRelevant, ct).ConfigureAwait(false) ??
                    throw new TimeoutException(L.F("Reception stopped at {0} of {1}. Check the route and start a new session.", done, count));
            }
            if (frame[0] == 'O')
            {
                // Repeated offers queued during human confirmation must not
                // consume the restart budget for an active transfer.
                if (done == 0) grants++;
                else resumed++;
                await Write(link, start == 0 ? Frame('A', id) : Data('A', id, start), ct).ConfigureAwait(false);
                continue;
            }

            int index = Read(frame.AsSpan(3));
            if (index < start)
            {
                await Write(link, Data('B', id, index - index % Window, [0, 0]), ct).ConfigureAwait(false);
                continue;
            }
            if (frame[0] == 'P') parity = frame[5..];
            else
            {
                if (parts[index] == null)
                {
                    parts[index] = frame[5..];
                    done++;
                    packetProgress?.Invoke(done, count);
                    progress?.Report(Math.Min(99, 100d * done / count));
                    status.Report(L.F("Receiving · {0} of {1}", done, count));
                }
                if (done == count) break;
                if (frame[0] == 'D') continue;
            }
            var gaps = Enumerable.Range(start, end - start).Where(i => parts[i] == null).ToArray();
            if (gaps.Length == 1)
            {
                if (parity == null) continue;
                for (int i = start; i < end; i++)
                    if (parts[i] is { } part)
                        for (int j = 0; j < part.Length; j++) parity[j] ^= part[j];
                int target = gaps[0];
                parts[target] = parity[..Math.Min(Chunk, size - target * Chunk)];
                repaired++; done++; gaps = [];
                packetProgress?.Invoke(done, count);
                status.Report(L.F("Receiving · {0} of {1} · {2} repaired", done, count, repaired));
                progress?.Report(Math.Min(99, 100d * done / count));
                if (done == count) break;
            }
            int mask = gaps.Sum(i => 1 << (i - start));
            await Write(link, Data('B', id, start, [0, (byte)mask]), ct).ConfigureAwait(false);
            if (mask == 0) { start = end; parity = null; }
        }

        var data = parts.SelectMany(p => p).ToArray();
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(offer.AsSpan(12)) ||
            (!palette && !ValidImage(data, width, height, 65535)))
        {
            // This picture was explicitly accepted. Report a failed receipt
            // on the same authenticated link so the sender can stop polling.
            await Write(link, Frame('X', id, [2]), ct).ConfigureAwait(false);
            throw new InvalidDataException(L.T("Private picture verification failed."));
        }
        var image = new SstvImage(data, width, height) { IsPalette = palette };
        ct.ThrowIfCancellationRequested();
        received?.Invoke(image, peer, repaired);
        progress?.Report(100);
        await Write(link, Frame('C', id), ct).ConfigureAwait(false);

        // The verified picture is already available locally. Only repeat C
        // for a fresh authenticated query for this same picture, at most twice.
        status.Report(L.T("Verified. Listening for a repeat receipt request…"));
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var repeat = await Wait(link, id, ResponseTime + radio.Gap * 2, f =>
                    link.Latest && ((f[0] == 'O' && f.AsSpan().SequenceEqual(offer)) ||
                        ((char)f[0] is 'P' or 'F' && IsPart(f, size, count, out _))), ct, completed: true).ConfigureAwait(false);
                if (repeat == null) break;
                await Write(link, Frame('C', id), ct).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or System.Threading.Channels.ChannelClosedException)
        { /* The first receipt was submitted and the picture is already verified. */ }
        return (image, peer, repaired);
    }
}
