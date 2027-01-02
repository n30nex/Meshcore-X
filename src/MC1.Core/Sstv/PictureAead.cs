using System.Security.Cryptography;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace MC1.Core.Sstv;

// S4 and S5 both use 96-bit authentication tags. CryptoKit only accepts
// 128-bit tags. On hosts without native support for the wire tag, use the
// Bouncy Castle AEAD provider already shipped with MeshCore on all platforms.
internal sealed class PictureAead : IDisposable
{
    public const int TagBytes = 12;
    private readonly AesGcm? _native;
    private readonly byte[]? _portableKey;

    public PictureAead(ReadOnlySpan<byte> key, bool usePortable = false)
    {
        if (!usePortable && AesGcm.IsSupported && AesGcm.TagByteSizes.MinSize <= TagBytes &&
            AesGcm.TagByteSizes.MaxSize >= TagBytes)
            _native = new AesGcm(key, TagBytes);
        else
            _portableKey = key.ToArray();
    }

    public void Seal(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plain, Span<byte> wire)
    {
        if (_native != null) _native.Encrypt(nonce, plain, wire[..^TagBytes], wire[^TagBytes..]);
        else Transform(true, nonce, plain, wire);
    }

    public void Open(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> wire, Span<byte> plain)
    {
        if (_native != null) _native.Decrypt(nonce, wire[..^TagBytes], wire[^TagBytes..], plain);
        else Transform(false, nonce, wire, plain);
    }

    private void Transform(bool encrypt, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> input, Span<byte> output)
    {
        var cipher = new GcmBlockCipher(new AesEngine());
        cipher.Init(encrypt, new AeadParameters(new KeyParameter(_portableKey!), TagBytes * 8, nonce.ToArray()));
        try
        {
            int written = cipher.ProcessBytes(input, output);
            // DoFinal performs the provider's constant-time authentication check.
            written += cipher.DoFinal(output[written..]);
            if (written != output.Length) throw new CryptographicException();
        }
        catch (InvalidCipherTextException)
        {
            CryptographicOperations.ZeroMemory(output);
            throw new AuthenticationTagMismatchException();
        }
    }

    public void Dispose()
    {
        _native?.Dispose();
        if (_portableKey != null) CryptographicOperations.ZeroMemory(_portableKey);
    }
}
