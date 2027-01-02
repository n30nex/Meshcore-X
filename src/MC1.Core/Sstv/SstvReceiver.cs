using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using static MC1.Core.Sstv.SstvWire;

namespace MC1.Core.Sstv;

internal sealed record SstvPartial(DateTimeOffset Seen, byte[][] Frames, byte? Path = null,
    bool MixedRoutes = false, int Requests = 0, DateTimeOffset? RequestedAt = null);

/// <summary>Silent and bounded. Keep four interleaved pictures per radio session.</summary>
public sealed class SstvReceiver
{
    private sealed class Pending(int size, bool coded)
    {
        public readonly int Size = size;
        public readonly bool Coded = coded;
        public readonly int Count = coded ? Plan(size).K : (size + Chunk - 1) / Chunk;
        public DateTimeOffset Seen;
        public readonly Dictionary<int, byte[]> Parts = [], Parity = [];
        public byte[]? Description;
        public string? Station;
        public int Fixed;
        public bool EndSeen, FooterSeen, MixedRoutes;
        public int Requests;
        public DateTimeOffset? RequestedAt;
        public byte? Path;
        public SstvImage? Mini;
        public readonly List<byte[]> Frames = [];
        public SstvUpdate? State;
    }

    private readonly Dictionary<string, Pending> _pending = [];
    private sealed class PreviewParts(int size, DateTimeOffset at)
    {
        public readonly int Size = size;
        public readonly DateTimeOffset At = at;
        public readonly byte[]?[] Frames = new byte[2][];
        public SstvImage? Image;

        public SstvImage? Add(int index, ReadOnlySpan<byte> frame)
        {
            if (Image != null || index > 1 || index == 0 && frame.Length < 82 || index == 1 && frame.Length > 144)
                return null;
            Frames[index] = frame.ToArray();
            if (Frames[0] is not { } first) return null;
            var lead = first.AsSpan(16, first.Length - 20);
            int width = Read(lead), height = Read(lead[2..]);
            if (width is < 1 or > 256 || height is < 1 or > 256) return null;
            Span<byte> bytes = stackalloc byte[216];
            lead[36..].CopyTo(bytes);
            int n = lead.Length - 36;
            if (!SHA256.HashData(bytes[..n]).AsSpan().SequenceEqual(lead[4..36]))
            {
                if (lead.Length != 128 || Frames[1] is not { } tail) return null;
                tail.AsSpan(16, tail.Length - 20).CopyTo(bytes[n..]);
                n += tail.Length - 20;
                if (!SHA256.HashData(bytes[..n]).AsSpan().SequenceEqual(lead[4..36])) return null;
            }
            else Frames[1] = null;
            return ValidImage(bytes[..n], width, height, 216) ? Image = new(bytes[..n].ToArray(), width, height) : null;
        }
    }
    private readonly Dictionary<string, PreviewParts> _previews = [];

    private IEnumerable<byte[]> Frames(string id, Pending x)
    {
        if (_previews.TryGetValue(id, out var preview) && preview.Size == x.Size)
            foreach (var frame in preview.Frames.OfType<byte[]>()) yield return frame;
        foreach (var frame in x.Frames) yield return frame;
    }

    private static SstvUpdate Partial(string id, Pending x)
    {
        uint mask = 0;
        if (!x.Coded)
            for (int i = 0; i < x.Count; i++)
                if (!x.Parts.ContainsKey(i)) mask |= 1u << i;
        return x.State = new(id, x.Station, x.Parts.Count, x.Count, x.Fixed, x.Coded,
            NeedsDescription: !x.Coded && x.Description == null)
        {
            LastPacket = x.Seen, Path = x.Path, PictureBytes = x.Size, Preview = x.Mini, Missing = mask,
            EndSeen = x.EndSeen, MixedRoutes = x.MixedRoutes, Requests = x.Requests, RequestedAt = x.RequestedAt,
            RepairSymbols = x.Coded ? x.Parts.Keys.Count(i => i >= x.Count) : 0
        };
    }

    internal SstvUpdate[] Incomplete(DateTimeOffset now) => _pending.Values
        .Where(x => now >= x.Seen && now - x.Seen < Lifetime && x.State != null)
        .OrderByDescending(x => x.Seen).Select(x => x.State!).ToArray();
    private readonly Queue<string> _finished = new();

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);
    internal void Remember(string id)
    {
        _finished.Enqueue(id);
        if (_finished.Count > 32) _finished.Dequeue();
    }

    internal SstvPartial[] Export(DateTimeOffset now) => _pending
        .Where(p => p.Value.Seen <= now && now - p.Value.Seen < Lifetime)
        .OrderBy(p => p.Value.Seen).Select(p => new SstvPartial(p.Value.Seen, Frames(p.Key, p.Value).ToArray(), p.Value.Path,
            p.Value.MixedRoutes, p.Value.Requests, p.Value.RequestedAt)).ToArray();

    internal SstvUpdate? Restore(SstvPartial[]? partial, DateTimeOffset now)
    {
        SstvUpdate? last = null;
        foreach (var item in (partial ?? []).Take(4))
        {
            if (item is not { Frames.Length: > 0 and <= 46 } || item.Seen > now || now - item.Seen >= Lifetime) continue;
            foreach (var frame in item.Frames)
            {
                if (frame == null || Push(frame, item.Seen, item.Path) is not { Invalid: false, Image: null } state ||
                    !_pending.TryGetValue(state.Id, out var pending)) continue;
                pending.MixedRoutes |= item.MixedRoutes;
                pending.Requests = Math.Clamp(item.Requests, 0, Repairs);
                if (item.RequestedAt is { } asked && asked <= now && now - asked < Lifetime)
                {
                    pending.RequestedAt = asked;
                    if (_lastRequest == null || asked > _lastRequest) _lastRequest = asked;
                }
                last = Partial(state.Id, pending);
            }
        }
        return last;
    }

    private DateTimeOffset? _lastRequest;
    internal TimeSpan RequestWait(SstvUpdate item, DateTimeOffset now, TimeSpan gap)
    {
        var quiet = item.EndSeen ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Max(5, 3 * gap.TotalSeconds));
        var next = item.LastPacket + quiet;
        if (_lastRequest is { } last && last.AddSeconds(30) > next) next = last.AddSeconds(30);
        return next > now ? next - now : TimeSpan.Zero;
    }

    // Re-evaluate the live buffer under the service lock. One slot is
    // consumed even if the radio cannot confirm whether the frame went out.
    internal byte[]? ReserveRequest(string id, PictureRoute route, string region, TimeSpan gap, DateTimeOffset now)
    {
        if (!_pending.TryGetValue(id, out var x) || x.State is not { } state || state.ReplyRoute != route ||
            x.Requests >= Repairs || now < x.Seen || now - x.Seen >= Lifetime || RequestWait(state, now, gap) > TimeSpan.Zero)
            return null;
        var packet = SstvRepairRequest.Encode(state, route, region);
        x.Requests++;
        x.RequestedAt = _lastRequest = now;
        Partial(id, x);
        return packet;
    }

    internal SstvUpdate? Latest(DateTimeOffset now) => _pending.Values
        .Where(p => now >= p.Seen && now - p.Seen < Lifetime).MaxBy(p => p.Seen)?.State;

    public SstvUpdate? Push(ReadOnlySpan<byte> frame, DateTimeOffset now, byte? path = null)
    {
        if (path is { } p && p != 255 && (p >= 192 || ((p >> 6) + 1) * (p & 63) > 64)) return null;
        if (frame.Length is < 21 or > 148 || !frame.StartsWith("MCB\x01"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(frame[^4..]) != Crc(frame[..^4])) return null;
        int type = frame[12], index = frame[13], size = Read(frame[14..]);
        if (size is < 26 or > Limit || size % 2 != 0) return null;
        string id = Convert.ToHexStringLower(frame[4..12]);
        if (_finished.Contains(id)) return null;
        foreach (var stale in _pending.Where(p => now - p.Value.Seen >= Lifetime).ToArray())
            _pending.Remove(stale.Key);
        foreach (var stale in _previews.Where(p => now - p.Value.At >= Lifetime).ToArray())
            _previews.Remove(stale.Key);
        if (type == 7)
        {
            // A preview never consumes an active picture slot, advances its
            // useful count, extends its expiry, or causes a completion alert.
            if (index > 1) return null;
            if (!_previews.TryGetValue(id, out var preview))
            {
                if (_previews.Count == 8) _previews.Remove(_previews.MinBy(p => p.Value.At).Key);
                _previews.Add(id, preview = new PreviewParts(size, now));
            }
            if (preview.Size != size || preview.Add(index, frame) is not { } mini ||
                !_pending.TryGetValue(id, out var pending) || pending.Size != size) return null;
            pending.Mini = mini;
            return Partial(id, pending);
        }
        int chunks = (size + Chunk - 1) / Chunk;
        var data = frame[16..^4];
        string? station = null;
        switch (type)
        {
            case 1 or 4:
                if (index != 0 || (station = ParseDescription(data, false)) == null) return null;
                break;
            case 2:
                if (index >= chunks || data.Length != Math.Min(Chunk, size - index * Chunk)) return null;
                break;
            case 3:
                if (index >= (chunks + 7) / 8 || data.Length != Chunk) return null;
                break;
            case 5:
                if (data.Length != Symbol + 1) return null;
                var (_, initial, extra) = Plan(size);
                int end = data[0], delta = end - initial;
                if (delta < 0 || delta % extra != 0 || delta > Repairs * extra || index >= end ||
                    delta > 0 && index < end - extra) return null;
                data = data[1..];
                break;
            default: return null;
        }

        if (!_pending.TryGetValue(id, out var x))
        {
            if (_pending.Count == 4) _pending.Remove(_pending.MinBy(p => p.Value.Seen).Key);
            _pending.Add(id, x = new Pending(size, type == 5));
        }
        if (x.Size != size || x.Coded != (type == 5)) return null;
        // A relayed copy and a direct copy can have the same payload.
        // Remember the ambiguity even if the data itself is a duplicate.
        bool changedRoute = false;
        if (path is { } heard)
        {
            if (x.Path is { } prior && (prior == 255) != (heard == 255) && !x.MixedRoutes)
                x.MixedRoutes = changedRoute = true;
            if (x.Path == null) changedRoute = true;
            x.Path = heard;
        }
        SstvUpdate? Duplicate() => changedRoute && x.State != null ? Partial(id, x) : null;
        if (type is 1 or 4)
        {
            if (x.Description != null)
            {
                if (type != 4 || x.FooterSeen || !x.Description.AsSpan().SequenceEqual(data)) return Duplicate();
            }
            else
            {
                x.Description = data.ToArray();
                x.Station = station;
            }
        }
        else if (!(type == 3 ? x.Parity : x.Parts).TryAdd(index, data.ToArray())) return Duplicate();
        x.FooterSeen |= type == 4;
        x.EndSeen = type == 4 || type == 5 && index == frame[16] - 1;
        x.Seen = now;
        if (x.Mini == null && _previews.TryGetValue(id, out var lead) && lead.Size == size) x.Mini = lead.Image;
        x.Frames.Add(frame.ToArray());

        if (!x.Coded)
        {
            if (x.Description == null) return Partial(id, x);
            foreach (var window in x.Parity.Keys) Repair(x, window);
        }
        else if (index == 0) x.Station = ParseDescription(data[..Header], true);
        if (x.Parts.Count < x.Count)
            return Partial(id, x);

        _pending.Remove(id);
        _previews.Remove(id);
        Remember(id);
        SstvUpdate Failed() => new(id, null, x.Count, x.Count, 0, x.Coded, Invalid: true);
        byte[] bytes;
        if (x.Coded)
        {
            var block = SstvErasure.Decode(x.Parts);
            x.Description = block[..Header];
            x.Station = ParseDescription(x.Description, true);
            if (x.Station == null || block.AsSpan(Header + size).ContainsAnyExcept((byte)0)) return Failed();
            bytes = block[Header..(Header + size)];
            x.Fixed = x.Parts.Keys.Count(i => i >= x.Count);
        }
        else
        {
            bytes = new byte[size];
            for (int i = 0; i < x.Count; i++) x.Parts[i].CopyTo(bytes, i * Chunk);
        }
        var desc = x.Description!;
        int width = Read(desc), height = Read(desc.AsSpan(2));
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(desc.AsSpan(4, 32)) ||
            !ValidImage(bytes, width, height)) return Failed();
        return new(id, x.Station, x.Count, x.Count, x.Fixed, x.Coded, new(bytes, width, height));
    }

    private static string? ParseDescription(ReadOnlySpan<byte> data, bool coded)
    {
        if (data.Length < 37 || Read(data) is < 1 or > 1024 || Read(data[2..]) is < 1 or > 1024) return null;
        int length = coded ? data[36] : data.Length - 36;
        if (length is < 1 or > 31 || coded && data[(37 + length)..].ContainsAnyExcept((byte)0)) return null;
        try
        {
            string name = Utf8.GetString(data.Slice(coded ? 37 : 36, length));
            return name == Label(name) ? name : null;
        }
        catch (DecoderFallbackException) { return null; }
    }

    private static void Repair(Pending x, int window)
    {
        int start = 8 * window, end = Math.Min(start + 8, x.Count), missing = -1;
        for (int i = start; i < end; i++)
        {
            if (x.Parts.ContainsKey(i)) continue;
            if (missing >= 0) return;
            missing = i;
        }
        if (missing < 0) return;
        var recovered = x.Parity[window].ToArray();
        for (int i = start; i < end; i++)
        {
            if (i == missing) continue;
            var part = x.Parts[i];
            for (int j = 0; j < part.Length; j++) recovered[j] ^= part[j];
        }
        int size = Math.Min(Chunk, x.Size - missing * Chunk);
        if (recovered.AsSpan(size).ContainsAnyExcept((byte)0)) return;
        x.Parts[missing] = recovered[..size];
        x.Fixed++;
    }
}
