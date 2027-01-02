using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using static MC1.Core.Sstv.SstvWire;

namespace MC1.Core.Sstv;

// MCB/1 type 8 is a public request, never a receipt or evidence of identity.
// A legacy receiver skips the extension. No name, text or private data is sent.
public sealed class SstvRepairRequest
{
    public const int MaxFrames = 12;
    public string Id { get; }
    public int Size { get; }
    public bool Recovery { get; }
    public int Needed { get; }
    public bool NeedsDescription { get; }
    public uint Missing { get; }
    internal uint Nonce { get; }
    internal uint Scope { get; }

    private SstvRepairRequest(ReadOnlySpan<byte> frame)
    {
        Id = Convert.ToHexStringLower(frame[4..12]);
        Size = Read(frame[14..]);
        Recovery = frame[17] == 5;
        NeedsDescription = frame[18] == 1;
        Needed = frame[19];
        Missing = BinaryPrimitives.ReadUInt32BigEndian(frame[20..]);
        Nonce = BinaryPrimitives.ReadUInt32BigEndian(frame[24..]);
        Scope = BinaryPrimitives.ReadUInt32BigEndian(frame[28..]);
    }

    internal static uint ScopeTag(PictureRoute route, string region) => route switch
    {
        PictureRoute.Nearby => 0,
        PictureRoute.Regional => BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(Utf8.GetBytes(Region(region)))) is > 0 and var tag
            ? tag : throw new ArgumentException("Choose a different region."),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    internal static byte[] Encode(SstvUpdate state, PictureRoute route, string region)
    {
        if (state.Image != null || state.Invalid || state.Received < 0 || state.Required < state.Received)
            throw new InvalidOperationException("There is no incomplete picture.");
        Span<byte> body = stackalloc byte[16];
        body[0] = 1;
        body[1] = state.Recovery ? (byte)5 : (byte)1;
        body[2] = state.NeedsDescription ? (byte)1 : (byte)0;
        body[3] = checked((byte)(state.Required - state.Received));
        BinaryPrimitives.WriteUInt32BigEndian(body[4..], state.Missing);
        RandomNumberGenerator.Fill(body[8..12]);
        BinaryPrimitives.WriteUInt32BigEndian(body[12..], ScopeTag(route, region));
        var frame = MakeFrame(Convert.FromHexString(state.Id), state.PictureBytes, 8, 0, body);
        return Parse(frame) != null ? frame : throw new InvalidOperationException("Invalid repair request.");
    }

    public static SstvRepairRequest? Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length != 36 || !frame.StartsWith("MCB\x01"u8) || frame[12] != 8 || frame[13] != 0 ||
            frame[16] != 1 || frame[17] is not (1 or 5) || frame[18] > 1 ||
            BinaryPrimitives.ReadUInt32BigEndian(frame[^4..]) != Crc(frame[..^4])) return null;
        var r = new SstvRepairRequest(frame);
        if (r.Size is < 26 or > Limit || r.Size % 2 != 0) return null;
        if (r.Recovery) return !r.NeedsDescription && r.Missing == 0 && r.Needed > 0 && r.Needed < Plan(r.Size).K ? r : null;
        int count = (r.Size + Chunk - 1) / Chunk;
        if ((count < 32 && r.Missing >> count != 0) || r.Needed != BitOperations.PopCount(r.Missing) ||
            (r.Needed == 0 && !r.NeedsDescription)) return null;
        return r;
    }
}

// Created only after the operator opts in and the picture has finished sending.
// Retain a single picture, in memory only. Requests never extend the window.
public sealed class SstvRepairOffer
{
    private readonly HashSet<uint> _answered = [];
    private readonly SstvPicture _picture;
    private readonly uint _tag;
    private readonly DateTimeOffset _opened;
    private DateTimeOffset _next;
    public DateTimeOffset Until => _opened + SstvReceiver.Lifetime;
    public int Remaining => Math.Min(Repairs - _answered.Count, _picture.Recovery ? _picture.Remaining : Repairs);
    public string Id => _picture.Id;
    public SstvRepairOffer(SstvPicture picture, PictureRoute route, string region, DateTimeOffset now)
    {
        if (!picture.Transmitted) throw new InvalidOperationException("Send the picture first.");
        _picture = picture;
        _tag = SstvRepairRequest.ScopeTag(route, region);
        _opened = _next = now;
    }

    // Call under the same gate as other picture sends, after confirming that
    // the original companion, channel, radio settings and consent are current.
    internal IReadOnlyList<byte[]> Reserve(SstvRepairRequest request, PictureRoute route, string region, DateTimeOffset now)
    {
        if (!Matches(request, route, region, now)) return [];
        _answered.Add(request.Nonce);
        _next = now.AddSeconds(30);
        return _picture.Requested(request);
    }

    public bool Matches(SstvRepairRequest request, PictureRoute route, string region, DateTimeOffset now) =>
        Remaining > 0 && now >= _next && now < Until && _tag == request.Scope &&
        _picture.Id == request.Id && _picture.Recovery == request.Recovery && _picture.Length == request.Size &&
        _tag == SstvRepairRequest.ScopeTag(route, region) && !_answered.Contains(request.Nonce);
}
