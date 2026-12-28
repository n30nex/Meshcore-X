using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using System.Text.Json;

namespace MC1.Windows.ViewModels;

public sealed partial class SettingsViewModel
{
    [RelayCommand]
    private Task ExportProfile() => Guard(async () =>
    {
        if (!await RequireDisconnected() || Core.Messages.ScreenLocked) return;
        if(Core.RadioId is not { } radio) { Message="Choose an offline radio first."; return; }
        var password=await AppHost.Dialogs.Prompt("Encrypt profile","Choose a passphrase of at least 12 characters. This file includes messages, channel keys, contacts, saved replies, bookmarks, RX logs and appearance preferences. Keep it private.",password:true);
        if(password==null) return;
        if(password.Trim().Length<12) { Message="Use a longer passphrase."; return; }
        if(password!=await AppHost.Dialogs.Prompt("Confirm passphrase","Enter the same passphrase again.",password:true)) { Message="Passphrases did not match."; return; }
        if(Core.RadioId!=radio || Core.Messages.ScreenLocked || !await RequireDisconnected())return;
        var bytes=await Task.Run(()=>ProfileTransfer.Write(Core.Db,radio,Core.Settings.Current,password));
        if(Core.RadioId!=radio || Core.Messages.ScreenLocked)return;
        await SaveDocument("Export encrypted profile","XCAN-profile.xcan","xcan","Encrypted XCAN profile",async path=>
        {
            if(Core.RadioId!=radio || Core.Messages.ScreenLocked)return;
            await AppHost.Dialogs.WriteBytes(path,bytes);
            Message="Encrypted profile saved. Open Import on your other device.";
        });
    });

    [RelayCommand]
    private Task ImportProfile() => Guard(async () =>
    {
        if(!await RequireDisconnected() || Core.Messages.ScreenLocked)return;
        var path=await AppHost.Dialogs.PickOpenFile("Import encrypted profile",["xcan"],"Encrypted XCAN profile");
        if(path==null)return;
        try
        {
            if(new FileInfo(path).Length>ProfileTransfer.Limit)throw new InvalidDataException("File exceeds 64 MB.");
            var password=await AppHost.Dialogs.Prompt("Unlock profile","Only open a transfer you created on a trusted device.",password:true);
            if(string.IsNullOrEmpty(password))return;
            var file=await Task.Run(()=>ProfileTransfer.Read(File.ReadAllBytes(path),password));
            var existing=Core.Db.GetRadio(file.Radio)!=null;
            var warning=existing?"This replaces the matching profile’s local contacts, channels, chats, bookmarks, room sessions and RX history. Export first to keep a copy.":"Adds this radio as an offline profile.";
            if(Core.Messages.ScreenLocked || !await AppHost.Dialogs.Confirm("Import profile · "+file.Radio[..8],
                $"{file.Contacts:N0} contacts · {file.Messages:N0} messages · {file.Rx:N0} RX entries\n\n{warning} Nothing is written to the radio.",existing?"Replace profile":"Import",existing))return;
            var style=await AppHost.Dialogs.Confirm("Use its appearance?","Cancel keeps this device’s display preferences.","Use imported style");
            await Core.RestoreLocalProfile(file,existing);
            if(style){Core.Settings.Update(file.ApplyStyle);Load();AppHost.ApplyTheme?.Invoke(ThemeValue);}
            _main.Chats.Reload();
            Message="Profile imported. Select a connection when ready.";
        }
        finally {AppHost.Dialogs.ReleaseImport(path);}
    });

    public int[] RetentionChoices { get; } = [0, 7, 30, 90];

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private int _pendingRetention;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _storageHealth = "Not checked";

    [RelayCommand]
    private async Task CheckStorage()
    {
        StorageHealth = "Checking…";
        try
        {
            StorageHealth = await Task.Run(Core.Db.QuickCheck) ? "Database OK" : "Database needs attention";
        }
        catch (Exception) { StorageHealth = "Check unavailable. Try again later."; }
    }

    [RelayCommand]
    private async Task ApplyRetention()
    {
        int days = PendingRetention;
        if (!RetentionChoices.Contains(days)) return;
        if (days > 0 && !await AppHost.Dialogs.Confirm("Limit RX history?",
            $"Permanently remove RX packets older than {days} days during maintenance for each connected radio. This can shorten coverage history. Chats and contacts are kept.", "Apply", true))
        {
            PendingRetention = Core.Settings.Current.RxRetentionDays;
            return;
        }
        Core.Settings.Update(s => s.RxRetentionDays = days);
        Message = days > 0 ? $"RX age limit set to {days} days." : "RX age limit off.";
    }

    [RelayCommand]
    private Task ExportHealth() => SaveDocument("Save diagnostic summary","XCAN-diagnostics.json","json","Diagnostic summary",async path =>
    {
        var health=new {
            version=Version,
            platform=OperatingSystem.IsAndroid()?"Android":OperatingSystem.IsMacOS()?"macOS":OperatingSystem.IsWindows()?"Windows":"Linux",
            architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            connection=Core.CurrentTarget?.Kind.ToString(),status=Core.Status.ToString(),
            storageCheck=StorageHealth, retentionDays=Core.Settings.Current.RxRetentionDays,
            rxLogging=Core.Settings.Current.RxLogEnabled, advanced=AdvancedMode, compact=CompactLayout,
            allocatedMiB=GC.GetTotalMemory(false)/1048576, databaseMiB=new FileInfo(Core.Db.Path).Length/1048576,
            appActive=Core.Messages.AppIsForeground, runtime=Environment.Version.ToString()
        };
        await AppHost.Dialogs.WriteText(path,JsonSerializer.Serialize(health,new JsonSerializerOptions {WriteIndented=true}));
        Message="Saved diagnostics without messages, logs, locations or device names.";
    });
}
