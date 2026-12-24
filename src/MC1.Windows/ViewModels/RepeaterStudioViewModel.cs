using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record StudioRepeater(ContactRecord Contact, long LastLogin, bool Connected, bool Managed, string Login)
{
    public string Name => Contact.DisplayName;
    public string Key => Contact.PublicKeyHex[..10];
    public string LastVisit => LastLogin > 0 ? L.F("Last sign-in {0}", Formatters.AgoMs(LastLogin)) : L.T("No sign-in yet");
}

public sealed partial class RepeaterStudioViewModel : ToolPage
{
    private IReadOnlyList<StudioRepeater> _all = [];
    private int _generation;
    [ObservableProperty] private IReadOnlyList<StudioRepeater> _rows = [];
    [ObservableProperty] private bool _managedOnly;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";

    public RepeaterStudioViewModel()
    {
        var reload = new Debouncer(TimeSpan.FromMilliseconds(250), () =>
        {
            if (AppHost.Main?.CurrentPage is ToolsViewModel tools && tools.Current == this) OnShown();
        });
        OnStatus(reload.Trigger);
        OnData(change =>
        {
            if (change.Kind is DataKind.Radio or DataKind.Sessions or DataKind.Contacts) reload.Trigger();
        });
    }

    public override void OnShown() => _ = Refresh();

    [RelayCommand]
    private async Task Refresh()
    {
        var generation = ++_generation;
        if (Core.RadioId is not { } radio)
        {
            _all = Rows = [];
            Summary = L.T("Connect a radio to see its repeaters.");
            return;
        }
        if (_all.FirstOrDefault()?.Contact.RadioId != radio) _all = Rows = [];
        Summary = L.T("Loading repeaters…");
        try
        {
            var connected = Core.IsConnected;
            var rows = await Task.Run(() =>
            {
                var sessions = Core.Db.GetRemoteSessions(radio).Where(s => !s.IsRoom)
                    .GroupBy(s => Convert.ToHexString(s.PublicKey))
                    .ToDictionary(g => g.Key, g => g.MaxBy(s => s.LastLogin), StringComparer.OrdinalIgnoreCase);
                var managed = Core.Db.ManagedRepeaters(radio);
                return Core.Db.GetContacts(radio)
                    .Where(c => c.ContactType == ContactType.Repeater && !c.IsBlocked && c.PublicKey.Length == 32)
                    .Select(c =>
                    {
                        sessions.TryGetValue(c.PublicKeyHex, out var session);
                        var signedIn = connected && session?.IsConnected == true;
                        var saved = Core.Secrets.HasPassword(c.PublicKey);
                        var last = session?.LastLogin ?? 0;
                        var login = saved ? Core.Secrets.CanPersist ? L.T("Saved login") : L.T("Login until quit")
                            : Core.Secrets.StorageUnavailable ? L.T("Login storage unavailable") : L.T("No saved login");
                        if (signedIn) login = L.T("Signed in") + " · " + login;
                        return new StudioRepeater(c, last, signedIn, signedIn || saved || last > 0 || managed.Contains(c.PublicKeyHex), login);
                    }).OrderByDescending(r => r.Connected).ThenByDescending(r => r.Managed)
                    .ThenByDescending(r => r.LastLogin).ThenBy(r => r.Name).ToList();
            });
            if (generation != _generation || Core.RadioId != radio) return;
            _all = rows;
            Filter();
        }
        catch
        {
            if (generation == _generation) Summary = L.T("Couldn’t load repeaters. Try refreshing.");
        }
    }

    partial void OnManagedOnlyChanged(bool value) => Filter();
    partial void OnSearchChanged(string value) => Filter();

    private void Filter()
    {
        var query = Search.Trim();
        Rows = _all.Where(r => (!ManagedOnly || r.Managed) && (r.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || r.Contact.PublicKeyHex.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();
        Summary = Rows.Count == 0
            ? ManagedOnly ? L.T("No matches. Turn off Managed only to see all repeaters.") : L.T("No matching repeaters in Contacts.")
            : L.F("{0} shown · {1} managed", Rows.Count, _all.Count(r => r.Managed));
    }

    [RelayCommand]
    private async Task Open(StudioRepeater row)
    {
        if (Core.RadioId is not { } radio || radio != row.Contact.RadioId ||
            Core.Db.GetContactByKey(radio, row.Contact.PublicKey) is not { ContactType: ContactType.Repeater, IsBlocked: false } contact)
        {
            await Refresh();
            return;
        }
        await AppHost.Dialogs.ShowDialog(new NodeManagementViewModel(contact), L.F("Manage {0}", contact.DisplayName), 920, 740);
        await Refresh();
    }
}
