using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed record RadioProfileIcon(string Name)
{
    public string IconKey => "Icon." + Name;
}

public sealed record ProfileLink(ConnectionTarget Target, bool IsLive)
{
    public string Hint => Target.Describe();
    public string Label => Target.Kind switch
    {
        ConnectionKind.Serial => "USB",
        ConnectionKind.Tcp => L.T("TCP / Wi-Fi"),
        _ => L.T("Bluetooth")
    };
}

public sealed record RadioProfileRow(string Id, string RadioName, string Nickname, RadioProfileIcon Icon, IReadOnlyList<ProfileLink> Links)
{
    public string Title => string.IsNullOrWhiteSpace(Nickname) ? RadioName : Nickname;
    public string Key => Id[..Math.Min(8, Id.Length)];
}

public sealed partial class ConnectViewModel
{
    [ObservableProperty] private IReadOnlyList<RadioProfileRow> _profiles = [];
    [ObservableProperty] private RadioProfileRow? _profile;
    [ObservableProperty] private string _editedNickname = "";
    [ObservableProperty] private RadioProfileIcon? _editedIcon;
    [ObservableProperty] private bool _editingProfile;

    public IReadOnlyList<RadioProfileIcon> ProfileIcons { get; } =
        MeshApp.RadioProfileIcons.Select(key => new RadioProfileIcon(key)).ToArray();

    private bool _refreshingProfiles;

    partial void OnProfileChanged(RadioProfileRow? value)
    {
        if (!_refreshingProfiles) SelectProfileBluetooth();
    }

    private void RefreshProfiles(string? prefer = null)
    {
        List<RadioProfileRow> rows = [];
        var active = Core.IsConnected ? Core.CurrentTarget : null;
        foreach (var radio in Core.Db.GetRadios())
        {
            if (Core.ProfileLinks(radio) is not { } saved) continue;
            List<ProfileLink> links = [];
            void Add(ConnectionTarget? target)
            {
                if (target != null) links.Add(new ProfileLink(target, RadioLinkRules.SameEndpoint(active, target)));
            }
            if (BluetoothSupported) Add(saved.Bluetooth);
            if (SerialSupported) Add(saved.Usb);
            Add(saved.Wifi);
            if (links.Count == 0) continue;
            var icon = ProfileIcons.FirstOrDefault(i => i.Name == saved.Icon) ?? ProfileIcons[0];
            rows.Add(new RadioProfileRow(radio.Id, radio.Name, saved.Nickname ?? "", icon, links));
        }
        // A profile refresh after editing or a failed connection must not replace
        // a device chosen explicitly in the scanner.
        var manual = SelectedBle is { SavedProfile: null } ? SelectedBle : null;
        _refreshingProfiles = true;
        try
        {
            Profiles = rows;
            Profile = rows.FirstOrDefault(row => row.Id == (prefer ?? Core.RadioId));
        }
        finally { _refreshingProfiles = false; }
        SelectProfileBluetooth();
        if (manual != null) SelectedBle = manual;
    }

    [RelayCommand]
    private void EditProfile()
    {
        if (Profile is not { } selected) return;
        StopScan();
        EditedNickname = selected.Nickname;
        EditedIcon = selected.Icon;
        Error = null;
        EditingProfile = true;
    }

    [RelayCommand] private void CancelEditProfile() => EditingProfile = false;

    [RelayCommand]
    private void SaveProfile()
    {
        if (Profile is not { } selected || EditedIcon == null) return;
        try
        {
            Core.SaveRadioProfile(selected.Id, EditedNickname, EditedIcon.Name);
            EditingProfile = false;
            RefreshProfiles(selected.Id);
            Error = null;
        }
        catch { Error = L.T("Couldn’t save this profile. Check the name and try again."); }
    }

    [RelayCommand]
    private Task ConnectProfile(ProfileLink link) =>
        Profile is { } profile && profile.Links.Contains(link) && !link.IsLive
            ? Connect(link.Target, profile.Id) : Task.CompletedTask;
}
