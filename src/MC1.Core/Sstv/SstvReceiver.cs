using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using static MC1.Core.Sstv.SstvWire;

namespace MC1.Core.Sstv;

internal sealed record SstvPartial(DateTimeOffset Seen, byte[][] Frames);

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
        public readonly List<byte[]> Frames = [];
        public SstvUpdate? State;
    }

    private readonly Dictionary<string, Pending> _pending = [];
    private readonly Queue<string> _finished = new();

    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);
    internal void Remember(string id)
    {
        _finished.Enqueue(id);
        if (_finished.Count > 32) _finished.Dequeue();
    }

    internal SstvPartial[] Export(DateTimeOffset now) => _pending.Values
        .Where(p => p.Seen <= now && now - p.Seen < Lifetime)
        .OrderBy(p => p.Seen).Select(p => new SstvPartial(p.Seen, p.Frames.ToArray())).ToArray();

    internal SstvUpdate? Restore(SstvPartial[]? partial, DateTimeOffset now)
    {
        SstvUpdate? last = null;
        foreach (var item in (partial ?? []).Take(4))
        {
            if (item is not { Frames.Length: > 0 and <= 44 } || item.Seen > now || now - item.Seen >= Lifetime) continue;
            foreach (var frame in item.Frames)
                if (Push(frame, item.Seen) is { Invalid: false, Image: null } state) last = state;
        }
        return last;
    }

    internal SstvUpdate? Latest(DateTimeOffset now) => _pending.Values
        .Where(p => now >= p.Seen && now - p.Seen < Lifetime).MaxBy(p => p.Seen)?.State;

    public SstvUpdate? Push(ReadOnlySpan<byte> frame, DateTimeOffset now)
    {
        if (frame.Length is < 21 or > 148 || !frame.StartsWith("MCB\x01"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(frame[^4..]) != Crc(frame[..^4])) return null;
        int type = frame[12], index = frame[13], size = Read(frame[14..]);
        if (size is < 26 or > Limit || size % 2 != 0) return null;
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

        string id = Convert.ToHexStringLower(frame[4..12]);
        if (_finished.Contains(id)) return null;
        foreach (var stale in _pending.Where(p => now - p.Value.Seen >= Lifetime).ToArray())
            _pending.Remove(stale.Key);
        if (!_pending.TryGetValue(id, out var x))
        {
            if (_pending.Count == 4) _pending.Remove(_pending.MinBy(p => p.Value.Seen).Key);
            _pending.Add(id, x = new Pending(size, type == 5));
        }
        if (x.Size != size || x.Coded != (type == 5)) return null;
        if (type is 1 or 4)
        {
            if (x.Description != null) return null;
            x.Description = data.ToArray();
            x.Station = station;
        }
        else if (!(type == 3 ? x.Parity : x.Parts).TryAdd(index, data.ToArray())) return null;
        x.Seen = now;
        x.Frames.Add(frame.ToArray());

        if (!x.Coded)
        {
            if (x.Description == null) return x.State = new(id, null, x.Parts.Count, x.Count, 0, false, NeedsDescription: true);
            foreach (var window in x.Parity.Keys) Repair(x, window);
        }
        else if (index == 0) x.Station = ParseDescription(data[..Header], true);
        if (x.Parts.Count < x.Count)
            return x.State = new(id, x.Station, x.Parts.Count, x.Count, x.Fixed, x.Coded);

        _pending.Remove(id);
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
