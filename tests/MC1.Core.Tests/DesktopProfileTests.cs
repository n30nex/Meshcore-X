using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class DesktopProfileTests
{
    [Fact]
    public void SettingsRoundTripWithPrivateUnixPermissions()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var settings = new SettingsStore(path);
            settings.Update(s => s.Theme = "Light");
            settings.Update(s => s.BeaconRegion = "YKF");
            var readback = new SettingsStore(path);
            Assert.Equal("Light", readback.Current.Theme);
            Assert.Equal("YKF", readback.Current.BeaconRegion);
            Assert.Single(Directory.GetFiles(dir.FullName));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void RemotePasswordsAreSessionOnlyWithoutWindowsProtection()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "secrets.bin");
            var store = new SecretStore(path);
            byte[] node = [1, 2, 3];
            store.SetPassword(node, "test-value");
            Assert.Equal("test-value", store.GetPassword(node));
            Assert.False(File.Exists(path));
            Assert.Null(new SecretStore(path).GetPassword(node));
            store.DeletePassword(node);
            Assert.Null(store.GetPassword(node));
        }
        finally { dir.Delete(recursive: true); }
    }
}
