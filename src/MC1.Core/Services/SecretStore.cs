using System.Security.Cryptography;
using System.Text.Json;

namespace MC1.Core.Services;

public interface IPasswordProtection
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>Per-profile remote logins. Never write a password without OS-backed protection.</summary>
public sealed class SecretStore(string path)
{
#if !XCAN_ANDROID_SHARED
    private sealed class WindowsProtection : IPasswordProtection
    {
        // Preserve the original DPAPI file format and entropy across app upgrades.
        private static readonly byte[] Entropy = "MeshCore.XCAN.Windows.v1"u8.ToArray();
        public byte[] Protect(byte[] plaintext) => ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);
        public byte[] Unprotect(byte[] ciphertext) => ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
    }

#endif

    private readonly object _gate = new();
    private Dictionary<string, string> _entries = new();
#if XCAN_ANDROID_SHARED
    // The Android activity installs Keystore protection before opening the profile.
    private IPasswordProtection? _protection;
#else
    private IPasswordProtection? _protection = OperatingSystem.IsWindows() ? new WindowsProtection() : null;
#endif
    private bool _loaded;
    public bool StorageUnavailable { get; private set; }
    public bool CanPersist => _protection is not null && !StorageUnavailable;

    // Installed at platform startup, before a login. Headless Unix tests never access a user's keyring.
    public void UseProtection(IPasswordProtection protection)
    {
        lock (_gate)
        {
            if (_loaded) throw new InvalidOperationException("Password storage already in use.");
            _protection = protection;
        }
    }

    private void Load()
    {
        if (_loaded) return;
        _loaded = true;
        if (_protection is null) return;
        try
        {
            byte[] encrypted;
            try { encrypted = File.ReadAllBytes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            var data = _protection.Unprotect(encrypted);
            try { _entries = JsonSerializer.Deserialize<Dictionary<string, string>>(data) ?? throw new JsonException(); }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        // A locked keyring or damaged file must never be replaced by an empty dictionary.
        catch { StorageUnavailable = true; }
    }

    private void Persist()
    {
        if (!CanPersist) return;
        var temp = path + "." + Path.GetRandomFileName();
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(_entries);
            byte[] encrypted;
            try { encrypted = _protection!.Protect(data); }
            finally { CryptographicOperations.ZeroMemory(data); }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var file = new FileStream(temp, options)) file.Write(encrypted);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            StorageUnavailable = true;
            try { File.Delete(temp); } catch { }
        }
    }

    /// <summary>Inspect saved login availability without exposing any credential to the list view.</summary>
    public bool HasPassword(byte[] nodeKey)
    {
        lock (_gate)
        {
            Load();
            return _entries.ContainsKey(Convert.ToHexString(nodeKey));
        }
    }

    public string? GetPassword(byte[] nodeKey)
    {
        lock (_gate)
        {
            Load();
            return _entries.GetValueOrDefault(Convert.ToHexString(nodeKey));
        }
    }

    public void SetPassword(byte[] nodeKey, string password)
    {
        lock (_gate)
        {
            Load();
            var key = Convert.ToHexString(nodeKey);
            if (_entries.GetValueOrDefault(key) == password) return;
            _entries[key] = password;
            Persist();
        }
    }

    public void DeletePassword(byte[] nodeKey)
    {
        lock (_gate)
        {
            Load();
            if (_entries.Remove(Convert.ToHexString(nodeKey))) Persist();
        }
    }
}
