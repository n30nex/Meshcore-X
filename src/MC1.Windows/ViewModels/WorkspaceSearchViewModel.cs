using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record WorkspaceResult(string Icon, string Title, string Subtitle, Action Open);

public sealed partial class WorkspaceSearchViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _main;
    private CancellationTokenSource? _pending;
    private string? _radio;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private IReadOnlyList<WorkspaceResult> _results = [];
    [ObservableProperty] private WorkspaceResult? _selected;

    public WorkspaceSearchViewModel(MainWindowViewModel main)
    {
        _main = main;
        OnData(c =>
        {
            if (c.Kind is DataKind.Radio or DataKind.Channels or DataKind.Sessions)
                Ui(() => { if (IsOpen && (_radio != Core.RadioId || c.Kind == DataKind.Channels)) Close(); });
        });
    }

    [RelayCommand]
    public void Show()
    {
        if (IsOpen || Core.Messages.ScreenLocked) return;
        _radio = Core.RadioId;
        IsOpen = true;
        _ = SearchAsync();
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        _pending?.Cancel();
        _radio = null;
        Query = "";
        Results = [];
        Selected = null;
    }

    public void Choose(WorkspaceResult? item)
    {
        if (!IsOpen || item is null || !Results.Contains(item)) return;
        var valid = Core.RadioId == _radio && !Core.Messages.ScreenLocked;
        Close();
        if (valid) item.Open();
    }

    partial void OnQueryChanged(string value)
    {
        if (IsOpen) _ = SearchAsync();
    }

    private async Task SearchAsync()
    {
        _pending?.Cancel();
        using var request = _pending = new CancellationTokenSource();
        var token = request.Token;
        var q = Query.Trim();
        var radio = _radio;
        Selected = null;
        Results = [];
        Hint = "Searching this PC…";
        try
        {
            if (q.Length > 0) await Task.Delay(160, token);
            bool Match(string text) => text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
            var rows = new List<WorkspaceResult>();
            if (radio is not null && q.Length != 0)
            {
                var found = await Task.Run(() => Core.Db.SearchWorkspace(radio, q, token), token);
                if (token.IsCancellationRequested || Core.RadioId != radio) return;
                foreach (var hit in found)
                {
                    var icon = hit.Kind switch
                    {
                        WorkspaceKind.Repeater => "Icon.RadioTower",
                        WorkspaceKind.Contact => "Icon.Account",
                        WorkspaceKind.Channel => "Icon.Pound",
                        WorkspaceKind.Room => "Icon.ForumOutline",
                        _ => "Icon.MessageTextOutline",
                    };
                    var label = hit.Kind == WorkspaceKind.Message
                        ? $"{hit.Title}  ·  {Formatters.AgoMs(hit.SortDate)}" : hit.Title;
                    rows.Add(new(icon, label, hit.Preview ?? hit.Kind.ToString(), () => Navigate(hit)));
                }
            }
            // Only use the existing regional snapshot. Typing should never trigger network queries.
            var region = _main.Map.Regional;
            var code = region.Region;
            if (q.Length > 0 && region.Enabled && code == BeaconViewModel.CurrentRegion)
            {
                foreach (var station in region.Rows.Where(r => Match(r.Node.Name) ||
                             r.Node.PublicKey.StartsWith(q, StringComparison.OrdinalIgnoreCase)).Take(6))
                    rows.Add(new("Icon.RadioTower", station.Node.Name, $"Beacon · {code} · {station.Identity}", () =>
                    {
                        if (code == BeaconViewModel.CurrentRegion)
                            _ = Guard(() => RegionalMapTools.InspectAsync(station.Node, code), "Beacon");
                    }));
            }
            foreach (var nav in _main.NavItems.Where(n => Match(n.Label)))
                rows.Add(new(nav.IconKey, nav.Label, "Go to page", () => _main.Navigate(nav.Page)));
            if (q.Length > 0)
            {
                foreach (var setting in _main.Settings.SearchTargets.Where(s =>
                    Match(s.Title) || Match(s.Category) || Match(s.Keywords)).OrderByDescending(s => Match(s.Title)).Take(10))
                    rows.Add(new("Icon.CogOutline", setting.Title, $"Settings · {setting.Category}", () =>
                    {
                        _main.Navigate(Page.Settings);
                        _main.Settings.ShowSetting(setting.Id);
                    }));
            }
            Results = rows;
            Selected = rows.FirstOrDefault();
            Hint = rows.Count == 0 ? "No matches. Try a different name or phrase."
                : radio is null ? "Pages and settings · connect a radio to search its history"
                : "On this PC · up to 5,000 recent messages per chat";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                Core.Log.Warn("Search", ex.GetType().Name);
                Hint = "Couldn’t search local history. Try again.";
            }
        }
        finally { if (_pending == request) _pending = null; }
    }

    private void Navigate(WorkspaceHit hit)
    {
        if (hit.Kind is WorkspaceKind.Contact or WorkspaceKind.Repeater)
        {
            _main.Navigate(Page.Contacts);
            _main.Contacts.Select(hit.Key);
        }
        else
        {
            // OpenByKeyForce selects the destination before showing Chats. Reversing the order
            // would mark the previously selected conversation as read on the way through.
            _main.Chats.OpenSearchResult(hit.Key, hit.MessageId);
        }
    }
}
