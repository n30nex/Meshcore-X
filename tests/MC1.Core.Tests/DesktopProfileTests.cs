using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class DesktopProfileTests
{
#if XCAN_PATCH_PREVIEW
    [Fact]
    public void RepeaterPreviewPinsBothPathsAndStartsWithPrompts()
    {
        const string expected = "MeshCore-XCAN-1113Preview1";
        Assert.Equal(expected, AppPaths.ProfileName);
        Assert.Equal(expected, AppPaths.ActiveProfile);
        Assert.Equal(expected, Path.GetFileName(AppPaths.LocalRoot));
        Assert.Equal(expected, AppPaths.ProfileForExecutable(expected, "MeshCore-XCAN-x64.exe"));
        Assert.True(new AppSettings().ConfirmRepeaterCommands);
        Assert.False(new AppSettings().ConnectOnLaunch);
        Assert.False(new AppSettings().StartWithWindows);
    }
#elif XCAN_UPDATER_PREVIEW
    [Fact]
    public void UpdaterUsesAnIsolatedProfileBeforeAndAfterRestart()
    {
        const string expected = "MeshCore-XCAN-UpdaterPreview";
        Assert.Equal(expected, AppPaths.ProfileName);
        Assert.Equal(expected, AppPaths.ActiveProfile);
        Assert.Equal(expected, Path.GetFileName(AppPaths.LocalRoot));
        Assert.Equal(expected, AppPaths.ProfileForExecutable("MeshCore-XCAN", AppPaths.UpdaterExecutable));
        Assert.False(new AppSettings().ConnectOnLaunch);
        Assert.False(new AppSettings().StartWithWindows);
    }
#elif XCAN_PERFORMANCE_PREVIEW
    [Fact]
    public void PerformancePreviewStartsWithItsOwnDataAndNoRadioConnection()
    {
        const string expected = "MeshCore-XCAN-1111PerformancePreview8";
        Assert.False(new AppSettings().WindowsHardwareAcceleration);
        Assert.Equal(expected, AppPaths.ProfileName);
        Assert.Equal(expected, AppPaths.ActiveProfile);
        Assert.Equal(expected, Path.GetFileName(AppPaths.LocalRoot));
        Assert.False(new AppSettings().ConnectOnLaunch);
        Assert.False(new AppSettings().StartWithWindows);
    }
#elif XCAN_UI_PREVIEW
    [Fact]
    public void UiPreviewKeepsPublicDataSeparate()
    {
        Assert.Equal("MeshCore-XCAN-UiPreview8", AppPaths.ProfileName);
        Assert.Equal(AppPaths.ProfileName, Path.GetFileName(AppPaths.LocalRoot));
        Assert.False(new AppSettings().ConnectOnLaunch);
        Assert.False(new AppSettings().StartWithWindows);
    }
#elif !(XCAN_CARTO_PREVIEW || XCAN_16_PREVIEW || XCAN_15_PREVIEW || XCAN_MAP_LAB || XCAN_WORKSPACE_PREVIEW)
    [Fact]
    public void PublicUpgradeReusesTheExistingProfile()
    {
        const string name = "MeshCore-XCAN";
        Assert.Equal(name, AppPaths.ProfileName);
        Assert.Equal(name, Path.GetFileName(AppPaths.LocalRoot));
        Assert.False(new AppSettings().ConnectOnLaunch);
    }
#endif
#if XCAN_CARTO_PREVIEW
    [Fact]
    public void CartoPreviewUsesAnIsolatedProfileAndWebViewStore()
    {
        const string expected = "MeshCore-XCAN-165Preview2";
        Assert.Equal(expected, AppPaths.ProfileName);
        Assert.Equal(expected, Path.GetFileName(AppPaths.LocalRoot));
    }
#endif

    [Fact]
    public void ChatSelectionIsImmediateInBackupAndFlushesSilently()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var store = new SettingsStore(path);
            int notifications = 0;
            store.Changed += () => notifications++;
            Assert.True(store.SetLastConversation("a|ch:0"));
            Assert.True(store.SetLastConversation("a|ch:2"));
            Assert.False(store.SetLastConversation("a|ch:2"));
            Assert.False(File.Exists(path));
            var backup = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(store.Export(), SettingsStore.JsonOptions)!;
            Assert.Equal("a|ch:2", backup.LastConversation);
            store.FlushLastConversation();
            Assert.Equal("a|ch:2", new SettingsStore(path).Current.LastConversation);
            Assert.True(store.SetLastConversation(null));
            store.FlushLastConversation();
            Assert.Null(new SettingsStore(path).Current.LastConversation);
            Assert.Equal(0, notifications);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void SettingsSaveAndRestoreSupersedePendingChatSelection()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var store = new SettingsStore(path);
            int notifications = 0;
            store.Changed += () => notifications++;
            store.SetLastConversation("a|ch:0");
            store.Update(s => s.ChatFontSize = 14);
            Assert.Equal("a|ch:0", new SettingsStore(path).Current.LastConversation);
            store.SetLastConversation("a|ch:2");
            store.Import("""{"LastConversation":"b|ch:0"}""");
            store.FlushLastConversation();
            Assert.Equal("b|ch:0", new SettingsStore(path).Current.LastConversation);
            Assert.Equal(2, notifications);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void OnlyOldPhoneDefaultsMigrateAndTheNewChoiceSurvivesRestart()
    {
        var settings = new AppSettings { ChatFontSize = 15, BubbleSpacing = 10 };
        settings.ApplyPhoneChatDefaults();
        Assert.Equal(13, settings.ChatFontSize);
        Assert.Equal(4, settings.BubbleSpacing);
        settings.ChatFontSize = 15;
        settings.BubbleSpacing = 10;
        var restored = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(
            System.Text.Json.JsonSerializer.Serialize(settings, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
        restored.ApplyPhoneChatDefaults();
        Assert.Equal(15, restored.ChatFontSize);
        Assert.Equal(10, restored.BubbleSpacing);
    }

    [Theory]
    [InlineData(18, 10)]
    [InlineData(15, 2)]
    public void KeepCustomPhoneLayout(int size, int gap)
    {
        var settings = new AppSettings { ChatFontSize = size, BubbleSpacing = gap };
        settings.ApplyPhoneChatDefaults();
        Assert.Equal(size, settings.ChatFontSize);
        Assert.Equal(gap, settings.BubbleSpacing);
    }

    [Fact]
    public void FreshInstallUsesGlassDefaultsAndUpgradeKeepsUserChoices()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "settings.json");
            var fresh = new SettingsStore(path);
            Assert.Equal("#0561D9", fresh.Current.AccentColor);
            Assert.Equal(15, fresh.Current.ChatFontSize);
            Assert.Equal(10, fresh.Current.BubbleSpacing);
            fresh.Update(s => { s.AccentColor = "#06788B"; s.ChatFontSize = 14; s.BubbleSpacing = 6; });
            var saved = new SettingsStore(path);
            Assert.Equal("#06788B", saved.Current.AccentColor);
            Assert.Equal(14, saved.Current.ChatFontSize);
            Assert.Equal(6, saved.Current.BubbleSpacing);
        }
        finally { dir.Delete(recursive: true); }
    }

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
