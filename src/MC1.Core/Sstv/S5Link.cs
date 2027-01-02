using System.Buffers.Text;
using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace MC1.Core.Sstv;

// The operator picks a specific wire version. Neither side negotiates a
// different carrier or falls back to a public, unscoped or directed route.
public enum PrivatePacketMode { Binary, Short }

public static class PrivatePacketModes
{
    public static int ChunkSize(this PrivatePacketMode mode) => mode switch
    {
        PrivatePacketMode.Binary => 128,
        PrivatePacketMode.Short => 24,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public static int MinimumProtocol(this PrivatePacketMode mode) => mode switch
    {
        PrivatePacketMode.Binary => 11,
        PrivatePacketMode.Short => 8,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}

// Mesh SSTV 95 / Binary 5 and Short 4. One ephemeral key pair per invitation.
// No private material is serialized.
internal sealed class S5Link : IDisposable
{
    private const string Alphabet = "!\"#$%&'()*+,-./0123456789;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[]^_" + "`" + "abcdefghijklmnopqrstuvwxyz{|}~";
    private readonly ECDiffieHellman _local = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _point;
    private readonly string _id;
    private readonly bool _usePortable;
    private readonly bool _binary;
    private string Prefix => _binary ? "S5" : "S4";
    private PictureAead? _out, _in;
    private uint _next, _high;
    private readonly HashSet<uint> _seen = [];
    public byte[] ChannelKey { get; private set; } = [];
    public string Code { get; private set; } = "";
    public ushort FirstId { get; private set; }
    public string Ping => Prefix + "?" + Pack(_point, null);
    public string? Reply { get; private set; }
    public static bool Supported => !OperatingSystem.IsBrowser();

    public S5Link(PrivatePacketMode mode = PrivatePacketMode.Binary, bool usePortable = false)
    {
        _usePortable = usePortable;
        _binary = mode switch
        {
            PrivatePacketMode.Binary => true,
            PrivatePacketMode.Short => false,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var q = _local.ExportParameters(false).Q;
        _point = [(byte)(2 | (q.Y![^1] & 1)), ..q.X!];
        _id = Full(q);
    }

    private static string Full(ECPoint q) => Base64Url.EncodeToString((byte[])[4, .. q.X!, .. q.Y!]);
    private static string Pack(byte[] point, string? target)
    {
        byte[] bytes = target == null ? point : [..point, .. Base64Url.DecodeFromChars(target)];
        var n = new BigInteger(bytes, true, true);
        var chars = new char[target == null ? 40 : 47];
        for (int i = chars.Length - 1; i >= 0; i--)
        {
            n = BigInteger.DivRem(n, 92, out var digit);
            chars[i] = Alphabet[(int)digit];
        }
        return new string(chars);
    }

    // Decode the SEC 1 compressed public point carried by S5. The platform
    // validates and imports the peer before it can take part in an agreement.
    private static ECPoint PublicPoint(byte[] xBytes, int parity)
    {
        var p = new BigInteger(Convert.FromHexString("FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF"), true, true);
        var b = new BigInteger(Convert.FromHexString("5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B"), true, true);
        var x = new BigInteger(xBytes, true, true);
        if (x >= p) throw new CryptographicException();
        var rhs = (x*x*x - 3*x + b) % p;
        var y = BigInteger.ModPow(rhs, (p + 1) / 4, p);
        if (y*y % p != rhs) throw new CryptographicException();
        if ((int)(y & 1) != parity) y = p - y;
        var raw = y.ToByteArray(true, true);
        var full = new byte[32];
        raw.CopyTo(full, 32 - raw.Length);
        return new ECPoint { X = xBytes, Y = full };
    }

    public bool Pair(string text, bool receiver)
    {
        if (_in != null || text.Length != (receiver ? 43 : 50) ||
            !text.StartsWith(Prefix + (receiver ? "?" : "!"), StringComparison.Ordinal)) return false;
        BigInteger value = 0;
        foreach (char c in text.AsSpan(3))
        {
            int digit = Alphabet.IndexOf(c);
            if (digit == -1) return false;
            value = value * 92 + digit;
        }
        var point = value.ToByteArray(true, true);
        if (point.Length != (receiver ? 33 : 39) || point[0] is not (2 or 3) ||
            !receiver && Base64Url.EncodeToString(point.AsSpan(33)) != _id[2..10]) return false;
        try
        {
            var q = PublicPoint(point[1..33], point[0] & 1);
            string other = Full(q);
            if (other == _id) return false;
            using var remote = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = q });
            bool first = string.CompareOrdinal(_id, other) < 0;
            var salt = SHA256.HashData(Encoding.ASCII.GetBytes(first ? _id + other : other + _id));
            var shared = _local.DeriveRawSecretAgreement(remote.PublicKey);
            Span<byte> keys = stackalloc byte[52];
            try
            {
                HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, keys, salt,
                    _binary ? "Canadaverse SSTV/5"u8 : "Canadaverse SSTV/4"u8);
                _out = new PictureAead(keys.Slice(first ? 16 : 32, 16), _usePortable);
                _in = new PictureAead(keys.Slice(first ? 32 : 16, 16), _usePortable);
                ChannelKey = keys[..16].ToArray();
                Code = Convert.ToHexString(keys[48..]).Insert(4, " ");
                FirstId = first ? (ushort)1 : (ushort)2;
                if (receiver) Reply = Prefix + "!" + Pack(_point, other[2..10]);
                return true;
            }
            finally { CryptographicOperations.ZeroMemory(shared); CryptographicOperations.ZeroMemory(keys); }
        }
        catch (CryptographicException) { return false; }
    }

    public bool UsesBinary(byte t) => _binary && t is ((byte)'D' or (byte)'F' or (byte)'P');
    public bool Latest { get; private set; }
    public byte[] Seal(byte[] plain)
    {
        if (_out == null || plain.Length < 3 || plain.Length > (UsesBinary(plain[0]) ? 133 : _binary ? 59 : 44))
            throw new InvalidOperationException();
        var result = new byte[plain.Length + 16];
        BinaryPrimitives.WriteUInt32BigEndian(result, checked(++_next));
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        result.AsSpan(0,4).CopyTo(nonce[8..]);
        _out.Seal(nonce, plain, result.AsSpan(4));
        return result;
    }

    public byte[]? Open(ReadOnlySpan<byte> wire, bool binary)
    {
        if (_in == null || wire.Length is < 19 or > 149 || (binary ? !_binary || wire.Length < 22 : wire.Length > (_binary ? 75 : 60))) return null;
        uint n = BinaryPrimitives.ReadUInt32BigEndian(wire);
        if (n == 0 || _seen.Contains(n) || (long)n <= (long)_high - 256) return null;
        var plain = new byte[wire.Length - 16];
        Span<byte> nonce = stackalloc byte[12];
        nonce.Clear();
        wire[..4].CopyTo(nonce[8..]);
        try { _in.Open(nonce, wire[4..], plain); }
        catch (CryptographicException) { return null; }
        if (UsesBinary(plain[0]) != binary) return null;
        Latest = n > _high;
        _high = Math.Max(_high, n);
        _seen.Add(n);
        _seen.RemoveWhere(s => (long)s <= (long)_high - 256);
        return plain;
    }

    public void Dispose()
    {
        _local.Dispose();
        _out?.Dispose();
        _in?.Dispose();
        CryptographicOperations.ZeroMemory(ChannelKey);
    }
}
