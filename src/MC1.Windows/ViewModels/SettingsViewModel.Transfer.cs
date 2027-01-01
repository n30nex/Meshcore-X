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
        if(Core.RadioId is not { } radio) { Message=L.T("Choose an offline radio first."); return; }
        var includeRx = true;
        var plan = await Task.Run(() => ProfileTransfer.Inspect(Core.Db, radio, Core.Settings.Current));
        if (Core.RadioId != radio || Core.Messages.ScreenLocked) return;
        if (!plan.Fits)
        {
            if (!await AppHost.Dialogs.Confirm(L.T("Profile exceeds 64 MiB"),
                L.T("Try a smaller copy without RX logs? Your local records will stay on this device."), L.T("Check smaller copy"))) return;
            includeRx = false;
            plan = await Task.Run(() => ProfileTransfer.Inspect(Core.Db, radio, Core.Settings.Current, false));
            if (Core.RadioId != radio || Core.Messages.ScreenLocked) return;
            if (!plan.Fits) { Message = L.T("This profile exceeds 64 MiB even without RX logs."); return; }
        }
        var included = L.F("{0:N0} contacts · {1:N0} messages · {2:N0} RX entries", plan.Contacts, plan.Messages, plan.Rx);
        var info = L.T("Includes channel keys, bookmarks, quick replies and appearance. Surveys, snapshots and trace paths stay here.");
        var password=await AppHost.Dialogs.Prompt(L.F("Export profile · {0:N1} MiB", plan.Bytes / 1048576d),
            $"{included}\n{info}\n\n" + L.T("Choose a passphrase of at least 12 characters. Keep this file private."),password:true);
        if(password==null) return;
        if(password.Trim().Length<12) { Message=L.T("Use a longer passphrase."); return; }
        if(password!=await AppHost.Dialogs.Prompt(L.T("Confirm passphrase"),L.T("Enter the same passphrase again."),password:true)) { Message=L.T("Passphrases did not match."); return; }
        if(Core.RadioId!=radio || Core.Messages.ScreenLocked || !await RequireDisconnected())return;
        var bytes=await Task.Run(()=>ProfileTransfer.Write(Core.Db,radio,Core.Settings.Current,password,includeRx));
        if(Core.RadioId!=radio || Core.Messages.ScreenLocked)return;
        await SaveDocument(L.T("Export encrypted profile"),"XCAN-profile.xcan","xcan",L.T("Encrypted XCAN profile"),async path=>
        {
            if(Core.RadioId!=radio || Core.Messages.ScreenLocked)return;
            await AppHost.Dialogs.WriteBytes(path,bytes);
            Message=L.T("Encrypted profile saved. Open Import on your other device.");
        });
    });

    [RelayCommand]
    private Task ImportProfile() => Guard(async () =>
    {
        if(!await RequireDisconnected() || Core.Messages.ScreenLocked)return;
        var path=await AppHost.Dialogs.PickOpenFile(L.T("Import encrypted profile"),["xcan"],L.T("Encrypted XCAN profile"));
        if(path==null)return;
        try
        {
            if(new FileInfo(path).Length>ProfileTransfer.Limit)throw new InvalidDataException(L.T("File exceeds 64 MiB."));
            var password=await AppHost.Dialogs.Prompt(L.T("Unlock profile"),L.T("Only open a transfer you created on a trusted device."),password:true);
            if(string.IsNullOrEmpty(password))return;
            var file=await Task.Run(()=>ProfileTransfer.Read(File.ReadAllBytes(path),password));
            var existing=Core.Db.GetRadio(file.Radio)!=null;
            var warning = existing ? L.T("Replaces local contacts, channels, chats, bookmarks, rooms and RX history. Export first to keep a copy.") : L.T("Adds this radio as an offline profile.");
            if(Core.Messages.ScreenLocked || !await AppHost.Dialogs.Confirm(L.T("Import profile · ")+file.Radio[..8],
                L.F("{0:N0} contacts · {1:N0} messages · {2:N0} RX entries",file.Contacts,file.Messages,file.Rx) +
                "\n\n" + warning + " " + L.T("Nothing is written to the radio."),existing?L.T("Replace profile"):L.T("Import"),existing))return;
            var style=await AppHost.Dialogs.Confirm(L.T("Use its appearance?"),L.T("Cancel keeps this device’s display preferences."),L.T("Use imported style"));
            await Core.RestoreLocalProfile(file,existing);
            if(style){Core.Settings.Update(file.ApplyStyle);Load();AppHost.ApplyTheme?.Invoke(ThemeValue);}
            _main.Chats.Reload();
            Message=L.T("Profile imported. Select a connection when ready.");
        }
        finally {AppHost.Dialogs.ReleaseImport(path);}
    });

    public int[] RetentionChoices { get; } = [0, 7, 30, 90];

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private int _pendingRetention;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _storageHealth = L.T("Not checked");

    [RelayCommand]
    private async Task CheckStorage()
    {
        StorageHealth = L.T("Checking…");
        try
        {
            StorageHealth = await Task.Run(Core.Db.QuickCheck) ? L.T("Database OK") : L.T("Database needs attention");
        }
        catch (Exception) { StorageHealth = L.T("Check unavailable. Try again later."); }
    }

    [RelayCommand]
    private async Task ApplyRetention()
    {
        int days = PendingRetention;
        if (!RetentionChoices.Contains(days)) return;
        if (days > 0 && !await AppHost.Dialogs.Confirm(L.T("Limit RX history?"),
            L.F("Permanently remove RX packets older than {0} days during maintenance for each connected radio. This can shorten coverage history. Chats and contacts are kept.", days), L.T("Apply"), true))
        {
            PendingRetention = Core.Settings.Current.RxRetentionDays;
            return;
        }
        Core.Settings.Update(s => s.RxRetentionDays = days);
        Message = days > 0 ? L.F("RX age limit set to {0} days.", days) : L.T("RX age limit off.");
    }

    [RelayCommand]
    private Task ExportHealth() => SaveDocument(L.T("Save diagnostic summary"),"XCAN-diagnostics.json","json",L.T("Diagnostic summary"),async path =>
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
        Message=L.T("Saved diagnostics without messages, logs, locations or device names.");
    });
}
