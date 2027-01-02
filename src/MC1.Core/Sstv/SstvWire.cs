using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MC1.Core.Sstv;

// Canadaverse SSTV / Mesh SSTV 95 public picture protocol. The MeshCore envelope is
// little-endian. MCB fields inside that envelope use network byte order.
public sealed record SstvImage(byte[] Bytes, int Width, int Height)
{
    // Mesh SSTV 95's compact 16 × 10 one-to-one test picture.
    public bool IsPalette { get; init; }
}
public sealed record SstvUpdate(string Id, string? Station, int Received, int Required,
    int Repaired, bool Recovery, SstvImage? Image = null, bool Invalid = false, bool NeedsDescription = false)
{
    // Present only for an incomplete public broadcast. A thumbnail is never a
    // verified gallery picture and must not be saved or acknowledged as one.
    public SstvImage? Preview { get; init; }
    public uint Missing { get; init; }
    public int PictureBytes { get; init; }
    public DateTimeOffset LastPacket { get; init; }
    public byte? Path { get; init; }
    public int RepairSymbols { get; init; }
    public bool EndSeen { get; init; }
    public bool MixedRoutes { get; init; }
    public int Requests { get; init; }
    public DateTimeOffset? RequestedAt { get; init; }
    public PictureRoute? ReplyRoute => MixedRoutes || Path == null ? null :
        Path == 255 ? PictureRoute.Nearby : PictureRoute.Regional;
}

public enum PictureRoute { Regional, Nearby }

public static class SstvWire
{
    public const ushort DataType = 0xfffc;
    public const int Limit = 4096, Symbol = 96, Header = 68, Chunk = 128, Repairs = 4;
    public const string Channel = "#sstv";
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly byte[] Key = SHA256.HashData("#sstv"u8)[..16];
    public static bool IsChannel(string? name, ReadOnlySpan<byte> secret) => name == Channel && secret.SequenceEqual(Key);
    public static bool IsCandidate(string? name, ReadOnlySpan<byte> secret) =>
        string.Equals(name?.Trim(), Channel, StringComparison.OrdinalIgnoreCase) || secret.SequenceEqual(Key);

    public static string Region(string? region)
    {
        var value = region?.Trim().ToLowerInvariant() ?? "";
        if (value.StartsWith('#')) value = value[1..];
        if (!Regex.IsMatch(value, "^[a-z0-9][a-z0-9-]{0,14}$", RegexOptions.CultureInvariant) ||
            value is "all" or "default" or "sstv" or "public" or "unscoped" or "global")
            throw new ArgumentException("Choose a local mesh region.");
        return "#" + value;
    }

    public static TimeSpan Interval(int sf, double bandwidthKhz, int cr) =>
        TimeSpan.FromMilliseconds(Math.Max(3000, Math.Ceiling(Airtime(sf, bandwidthKhz, cr).TotalMilliseconds / 10) * 100));

    // Same conservative 235-byte LoRa budget as Mesh SSTV 95. No duty cycle shortcut for direct packets.
    public static TimeSpan Airtime(int sf, double bandwidthKhz, int cr)
    {
        if (sf is < 5 or > 12 || !double.IsFinite(bandwidthKhz) || bandwidthKhz is < 7 or > 1000 || cr is < 5 or > 8)
            return TimeSpan.FromSeconds(3);
        double symbol = (1 << sf) / bandwidthKhz;
        var symbols = 8 + Math.Ceiling((8 * 235 - 4 * sf + 44) / (4d * (sf - (symbol >= 16 ? 2 : 0)))) * cr;
        return TimeSpan.FromMilliseconds((symbols + 12.25) * symbol);
    }

    internal static string Label(string? name)
    {
        var result = new StringBuilder();
        int bytes = 0;
        bool gap = false;
        foreach (var rune in (name ?? "").Normalize().EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || "<>&\"'".Contains(rune.ToString(), StringComparison.Ordinal) ||
                Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control or
                    System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.OtherNotAssigned or
                    System.Globalization.UnicodeCategory.PrivateUse)
            {
                gap = result.Length > 0;
                continue;
            }
            bytes += (gap ? 1 : 0) + rune.Utf8SequenceLength;
            if (bytes > 31) break;
            if (gap) result.Append(' ');
            result.Append(rune);
            gap = false;
        }
        return result.Length == 0 ? "Station" : result.ToString();
    }

    internal static int Read(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt16BigEndian(b);
    internal static void Put(Span<byte> b, int n) => BinaryPrimitives.WriteUInt16BigEndian(b, checked((ushort)n));
    internal static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var value = uint.MaxValue;
        foreach (var b in bytes)
        {
            value ^= b;
            for (int bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
        }
        return ~value;
    }

    public static bool ValidImage(ReadOnlySpan<byte> data, int width, int height) => ValidImage(data, width, height, Limit);

    internal static bool ValidImage(ReadOnlySpan<byte> data, int width, int height, int maxSize)
    {
        if (width is < 1 or > 1024 || height is < 1 or > 1024 || data.Length < 26 || data.Length > maxSize ||
            !data.StartsWith("RIFF"u8) || !data[8..].StartsWith("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != data.Length - 8) return false;
        var chunks = data[12..];
        var count = 0;
        while (!chunks.IsEmpty)
        {
            if (chunks.Length < 8) return false;
            var tag = chunks[..4];
            var n = BinaryPrimitives.ReadUInt32LittleEndian(chunks[4..]);
            if (n + (long)(n & 1) > chunks.Length - 8) return false;
            var b = chunks.Slice(8, (int)n);
            chunks = chunks[(8 + (int)n + (int)(n & 1))..];
            if (tag.SequenceEqual("ANIM"u8) || tag.SequenceEqual("ANMF"u8)) return false;
            if (tag.SequenceEqual("VP8X"u8))
            {
                if (n < 10 || (b[0] & 2) != 0 || Le24(b[4..]) + 1 != width || Le24(b[7..]) + 1 != height) return false;
            }
            else if (tag.SequenceEqual("VP8 "u8))
            {
                if (n < 10 || Le24(b[3..]) != 0x2a019d ||
                    (BinaryPrimitives.ReadUInt16LittleEndian(b[6..]) & 16383) != width ||
                    (BinaryPrimitives.ReadUInt16LittleEndian(b[8..]) & 16383) != height) return false;
                count++;
            }
            else if (tag.SequenceEqual("VP8L"u8))
            {
                if (n < 5 || b[0] != 0x2f) return false;
                var dims = BinaryPrimitives.ReadUInt32LittleEndian(b[1..]);
                if ((dims & 16383) + 1 != width || ((dims >> 14) & 16383) + 1 != height) return false;
                count++;
            }
        }
        return count == 1;
        static int Le24(ReadOnlySpan<byte> b) => b[0] + (b[1] << 8) + (b[2] << 16);
    }

    internal static (int K, int Initial, int Extra) Plan(int size)
    {
        int k = (Header + size + Symbol - 1) / Symbol;
        return (k, k <= 2 ? 6 : k <= 4 ? 2 * k + 2 : (3 * k + 1) / 2, Math.Clamp(k, 4, 12));
    }

    internal static byte[] MakeFrame(ReadOnlySpan<byte> id, int size, byte kind, int index, ReadOnlySpan<byte> part)
    {
        if (id.Length != 8) throw new ArgumentException("Invalid picture ID.");
        var frame = new byte[20 + part.Length];
        "MCB\x01"u8.CopyTo(frame);
        id.CopyTo(frame.AsSpan(4));
        frame[12] = kind;
        frame[13] = checked((byte)index);
        Put(frame.AsSpan(14), size);
        part.CopyTo(frame.AsSpan(16));
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Crc(frame.AsSpan(0, frame.Length - 4)));
        return frame;
    }

    public static int FrameCount(int size, bool recovery)
    {
        int parts = (size + Chunk - 1) / Chunk;
        return recovery ? Plan(size).Initial : 2 + parts + (parts + 7) / 8;
    }
}

public sealed class SstvPicture
{
    private readonly byte[] _id = RandomNumberGenerator.GetBytes(8);
    private readonly byte[] _source, _description;
    private readonly byte[][] _preview;
    private int _round;
    internal int Length => _source.Length;
    internal bool Transmitted => _round > 0;
    public string Id => Convert.ToHexStringLower(_id);
    public bool Recovery { get; }
    public int Remaining => Recovery ? SstvWire.Repairs + 1 - _round : 1 - _round;
    public int NextCount => Remaining <= 0 ? 0 : _round == 0 ? SstvWire.FrameCount(_source.Length, Recovery) + _preview.Length : SstvWire.Plan(_source.Length).Extra;

    public SstvPicture(SstvImage image, string station, bool recovery, SstvImage? preview = null)
    {
        if (!SstvWire.ValidImage(image.Bytes, image.Width, image.Height))
            throw new ArgumentException("Expected a static WebP picture up to 4096 bytes.");
        _source = image.Bytes.ToArray();
        Recovery = recovery;
        _preview = preview == null ? [] : MakePreview(preview);
        var label = SstvWire.Utf8.GetBytes(SstvWire.Label(station));
        _description = new byte[recovery ? SstvWire.Header : 36 + label.Length];
        SstvWire.Put(_description, image.Width);
        SstvWire.Put(_description.AsSpan(2), image.Height);
        SHA256.HashData(_source, _description.AsSpan(4, 32));
        if (recovery) _description[36] = (byte)label.Length;
        label.CopyTo(_description, recovery ? 37 : 36);
    }

    private byte[] Frame(byte kind, int index, ReadOnlySpan<byte> part) =>
        SstvWire.MakeFrame(_id, _source.Length, kind, index, part);

    private byte[][] MakePreview(SstvImage mini)
    {
        if (mini.Width > 256 || mini.Height > 256 || !SstvWire.ValidImage(mini.Bytes, mini.Width, mini.Height, 216))
            throw new ArgumentException("Invalid preview.");
        var body = new byte[36 + mini.Bytes.Length];
        SstvWire.Put(body, mini.Width);
        SstvWire.Put(body.AsSpan(2), mini.Height);
        SHA256.HashData(mini.Bytes, body.AsSpan(4, 32));
        mini.Bytes.CopyTo(body, 36);
        return body.Length <= 128 ? [Frame(7, 0, body)] :
            [Frame(7, 0, body.AsSpan(0, 128)), Frame(7, 1, body.AsSpan(128))];
    }

    internal IReadOnlyList<byte[]> Requested(SstvRepairRequest request)
    {
        if (Recovery)
        {
            // Reserve the whole batch. Unused indices are retired, not reused.
            return ReserveBatch().Take(request.Needed).ToArray();
        }
        var frames = new List<byte[]>(SstvRepairRequest.MaxFrames);
        if (request.NeedsDescription) frames.Add(Frame(1, 0, _description));
        for (int i = 0; i < 32 && frames.Count < SstvRepairRequest.MaxFrames; i++)
        {
            if ((request.Missing & (1u << i)) == 0) continue;
            int at = i * SstvWire.Chunk;
            frames.Add(Frame(2, i, _source.AsSpan(at, Math.Min(SstvWire.Chunk, _source.Length - at))));
        }
        return frames;
    }

    // Reserve even a cancelled round. Never re-use a possibly transmitted recovery index.
    public IReadOnlyList<byte[]> ReserveBatch()
    {
        if (Remaining <= 0) throw new InvalidOperationException("No more repair rounds.");
        int round = _round++;
        var frames = new List<byte[]>();
        if (round == 0) frames.AddRange(_preview);
        if (!Recovery)
        {
            frames.Add(Frame(1, 0, _description));
            var parity = new byte[SstvWire.Chunk];
            for (int i = 0, at = 0; at < _source.Length; i++, at += SstvWire.Chunk)
            {
                var part = _source.AsSpan(at, Math.Min(SstvWire.Chunk, _source.Length - at));
                frames.Add(Frame(2, i, part));
                for (int j = 0; j < part.Length; j++) parity[j] ^= part[j];
                if (i % 8 == 7 || at + part.Length == _source.Length)
                {
                    frames.Add(Frame(3, i / 8, parity));
                    Array.Clear(parity);
                }
            }
            frames.Add(Frame(4, 0, _description));
        }
        else
        {
            var (k, initial, extra) = SstvWire.Plan(_source.Length);
            var raw = new byte[k * SstvWire.Symbol];
            _description.CopyTo(raw, 0);
            _source.CopyTo(raw, SstvWire.Header);
            int end = initial + round * extra;
            for (int index = round == 0 ? 0 : end - extra; index < end; index++)
            {
                var part = new byte[1 + SstvWire.Symbol];
                part[0] = (byte)end;
                SstvErasure.Encode(raw, index, part.AsSpan(1));
                frames.Add(Frame(5, index, part));
            }
        }
        return frames;
    }
}
