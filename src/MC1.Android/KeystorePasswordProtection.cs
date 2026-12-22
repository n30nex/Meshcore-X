using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using MC1.Core.Services;

namespace Xcan.Mobile;

/// <summary>The key stays in Android Keystore, scoped to this installation's app ID.</summary>
internal sealed class KeystorePasswordProtection : IPasswordProtection
{
    private const string Provider = "AndroidKeyStore";
    private const string Alias = "xcan.remote-logins.v1";
    private const string Transformation = "AES/GCM/NoPadding";
    private const int NonceSize = 12;

    private static IKey Key(bool create)
    {
        using var store = KeyStore.GetInstance(Provider)!;
        store.Load(null, null);
        if (store.GetKey(Alias, null) is { } existing) return existing;
        if (!create) throw new InvalidDataException();
        using var generator = KeyGenerator.GetInstance("AES", Provider)!;
        using var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        builder.SetBlockModes(["GCM"]);
        builder.SetEncryptionPaddings(["NoPadding"]);
        builder.SetKeySize(256);
        using var parameters = builder.Build();
        generator.Init(parameters!);
        return generator.GenerateKey()!;
    }

    public byte[] Protect(byte[] plaintext)
    {
        using var key = Key(create: true);
        using var cipher = Cipher.GetInstance(Transformation)!;
        cipher.Init(CipherMode.EncryptMode, key);
        var nonce = cipher.GetIV();
        if (nonce?.Length != NonceSize) throw new InvalidDataException();
        return [.. nonce, .. cipher.DoFinal(plaintext)!];
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        if (ciphertext.Length < NonceSize + 16) throw new InvalidDataException();
        using var key = Key(create: false);
        using var cipher = Cipher.GetInstance(Transformation)!;
        using var parameters = new GCMParameterSpec(128, ciphertext[..NonceSize]);
        cipher.Init(CipherMode.DecryptMode, key, parameters);
        return cipher.DoFinal(ciphertext[NonceSize..])!;
    }
}
