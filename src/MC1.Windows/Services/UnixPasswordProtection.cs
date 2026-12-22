using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MC1.Core.Services;

namespace MC1.Windows.Services;

/// <summary>Keep a random profile key in the login keyring. Only ciphertext lives beside the database.</summary>
internal sealed class UnixPasswordProtection(string profile) : IPasswordProtection
{
    private const string SecretTool = "/usr/bin/secret-tool";
    private const string Service = "org.canadaverse.meshcore.xcan.logins";
    private const int KeySize = 32, NonceSize = 12, TagSize = 16;
    private readonly string _account = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)));
    private byte[]? _key;

    public static bool IsAvailable => (OperatingSystem.IsMacOS() ||
        (OperatingSystem.IsLinux() && File.Exists(SecretTool))) && AesGcm.IsSupported;

    public byte[] Protect(byte[] plaintext)
    {
        var data = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = data.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(Key(create: true), TagSize);
        aes.Encrypt(nonce, plaintext, data.AsSpan(NonceSize + TagSize), data.AsSpan(NonceSize, TagSize));
        return data;
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        if (ciphertext.Length < NonceSize + TagSize) throw new InvalidDataException();
        var data = new byte[ciphertext.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Key(create: false), TagSize);
        aes.Decrypt(ciphertext.AsSpan(0, NonceSize), ciphertext.AsSpan(NonceSize + TagSize),
            ciphertext.AsSpan(NonceSize, TagSize), data);
        return data;
    }

    // SecretStore serializes all access. Never replace a key for an existing unreadable vault.
    private byte[] Key(bool create)
    {
        if (_key != null) return _key;
        var key = OperatingSystem.IsMacOS() ? MacKey(create) : LinuxKey(create);
        if (key.Length != KeySize) throw new CryptographicException();
        return _key = key;
    }

    private byte[] LinuxKey(bool create)
    {
        if (!create) return Convert.FromBase64String(RunSecretTool(null));
        var key = RandomNumberGenerator.GetBytes(KeySize);
        RunSecretTool(Convert.ToBase64String(key));
        return key;
    }

    private string RunSecretTool(string? value)
    {
        var info = new ProcessStartInfo(SecretTool)
        {
            UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        info.ArgumentList.Add(value == null ? "lookup" : "store");
        if (value != null) info.ArgumentList.Add("--label=MeshCore-XCAN logins");
        foreach (var arg in new[] { "application", Service, "profile", _account }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException();
        var output = process.StandardOutput.ReadToEndAsync();
        process.BeginErrorReadLine();
        // secret-tool reads the key from stdin. Never pass it on the command line.
        if (value != null) process.StandardInput.Write(value);
        process.StandardInput.Close();
        if (!process.WaitForExit(20_000))
        {
            process.Kill();
            throw new TimeoutException();
        }
        if (process.ExitCode != 0) throw new CryptographicException();
        return output.GetAwaiter().GetResult();
    }

    private byte[] MacKey(bool create)
    {
        var service = Encoding.UTF8.GetBytes(Service);
        var account = Encoding.UTF8.GetBytes(_account);
        var status = SecKeychainFindGenericPassword(0, service.Length, service, account.Length, account,
            out int size, out var data, 0);
        if (status == -25300 && create) // errSecItemNotFound
        {
            var generated = RandomNumberGenerator.GetBytes(KeySize);
            if (SecKeychainAddGenericPassword(0, service.Length, service, account.Length, account,
                generated.Length, generated, 0) != 0) throw new CryptographicException();
            return generated;
        }
        if (status != 0) throw new CryptographicException();
        try
        {
            if (size != KeySize || data == 0) throw new CryptographicException();
            var key = new byte[size];
            Marshal.Copy(data, key, 0, size);
            return key;
        }
        finally { SecKeychainItemFreeContent(0, data); }
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)]
    private static extern int SecKeychainFindGenericPassword(nint chain, int serviceLen, byte[] service,
        int accountLen, byte[] account, out int size, out nint data, nint item);
    [DllImport(Security)]
    private static extern int SecKeychainAddGenericPassword(nint chain, int serviceLen, byte[] service,
        int accountLen, byte[] account, int size, byte[] data, nint item);
    [DllImport(Security)]
    private static extern int SecKeychainItemFreeContent(nint attrs, nint data);
}
