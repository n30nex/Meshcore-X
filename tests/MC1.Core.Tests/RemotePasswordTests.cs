using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class RemotePasswordTests
{
    // Keep the mock keyring in memory. The only bytes given to SecretStore for disk are opaque item IDs.
    private sealed class TestProtection : IPasswordProtection
    {
        private readonly Dictionary<Guid, byte[]> _items = new();
        public bool Locked { get; set; }
        public int Writes { get; private set; }

        public byte[] Protect(byte[] plaintext)
        {
            if (Locked) throw new CryptographicException();
            Writes++;
            var id = Guid.NewGuid();
            _items.Add(id, plaintext.ToArray());
            return id.ToByteArray();
        }

        public byte[] Unprotect(byte[] ciphertext) => Locked
            ? throw new CryptographicException() : _items[new Guid(ciphertext)].ToArray();
    }

    private static SecretStore Restart(string path, TestProtection platform)
    {
        var next = new SecretStore(path);
        next.UseProtection(platform);
        return next;
    }

    private sealed class CancelOnWait(CancellationTokenSource cancellation) : IProgress<int>
    {
        public void Report(int value) => cancellation.Cancel();
    }

    [Fact]
    public async Task CancellingWhileWaitingDoesNotRetryOrSaveAnInFlightLogin()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var node = app.Contacts.GetAll().First(c => c.Name == "Hilltop Repeater");
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            app.Remote.LoginAsync(node, "password", true, new CancelOnWait(cancel), cancel.Token)
                .WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.Null(app.Remote.StoredPassword(node.PublicKey));
        Assert.DoesNotContain(app.Remote.Sessions(), session => session.IsConnected);
    }

    [Fact]
    public async Task OnlySuccessfulOptedInLoginPersistsAndUncheckingForgets()
    {
        await using var fixture = new AppFixture();
        var platform = new TestProtection();
        var app = fixture.App;
        app.Secrets.UseProtection(platform);
        await fixture.ConnectAsync();
        var node = app.Contacts.GetAll().First(c => c.Name == "Hilltop Repeater");
        var path = Path.Combine(fixture.Root, "secrets.bin");

        await app.Remote.LoginAsync(node, "password", remember: false);
        Assert.False(File.Exists(path));
        Assert.Null(app.Remote.StoredPassword(node.PublicKey));
        await app.Remote.LoginAsync(node, "password", remember: true);
        Assert.Equal("password", Restart(path, platform).GetPassword(node.PublicKey));
        Assert.DoesNotContain("password", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        await Assert.ThrowsAsync<RemoteNodeException>(() => app.Remote.LoginAsync(node, "wrong", remember: true));
        await Assert.ThrowsAsync<RemoteNodeException>(() => app.Remote.LoginAsync(node, "wrong", remember: false));
        Assert.Equal(1, platform.Writes);
        Assert.Equal("password", Restart(path, platform).GetPassword(node.PublicKey));

        await app.Remote.LoginAsync(node, "password", remember: false);
        Assert.Null(app.Remote.StoredPassword(node.PublicKey));
        Assert.Null(Restart(path, platform).GetPassword(node.PublicKey));
    }

    [Fact]
    public async Task SaveFailureDoesNotUndoLoginOrReplacePreviouslySavedPasswords()
    {
        await using var fixture = new AppFixture();
        var platform = new TestProtection();
        var app = fixture.App;
        app.Secrets.UseProtection(platform);
        await fixture.ConnectAsync();
        var node = app.Contacts.GetAll().First(c => c.Name == "Hilltop Repeater");
        var other = node.PublicKey.ToArray();
        other[^1] ^= 1;
        var path = Path.Combine(fixture.Root, "secrets.bin");
        app.Secrets.SetPassword(other, "other");
        var before = File.ReadAllBytes(path);
        platform.Locked = true;
        Assert.True((await app.Remote.LoginAsync(node, "password", remember: true)).IsAdmin);
        Assert.True(app.Secrets.StorageUnavailable);
        Assert.Equal("password", app.Remote.StoredPassword(node.PublicKey));

        var locked = Restart(path, platform);
        Assert.Null(locked.GetPassword(other));
        Assert.False(locked.CanPersist);
        locked.SetPassword(node.PublicKey, "session-only");
        Assert.Equal(before, File.ReadAllBytes(path));
        platform.Locked = false;
        var restored = Restart(path, platform);
        Assert.Equal("other", restored.GetPassword(other));
        Assert.Null(restored.GetPassword(node.PublicKey));
        restored.DeletePassword(other);
        Assert.Null(Restart(path, platform).GetPassword(other));
    }

    [Fact]
    public void WindowsCanOpenTheOriginalDpapiFileAndSaveChangesAcrossRestarts()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "secrets.bin");
            byte[] key = [1, 2, 3];
            var data = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["010203"] = "previous" });
            File.WriteAllBytes(path, ProtectedData.Protect(data, "MeshCore.XCAN.Windows.v1"u8.ToArray(),
                DataProtectionScope.CurrentUser));
            var store = new SecretStore(path);
            Assert.Equal("previous", store.GetPassword(key));
            store.SetPassword(key, "next");
            var restarted = new SecretStore(path);
            Assert.Equal("next", restarted.GetPassword(key));
            restarted.DeletePassword(key);
            Assert.Null(new SecretStore(path).GetPassword(key));
        }
        finally { dir.Delete(recursive: true); }
    }
}
