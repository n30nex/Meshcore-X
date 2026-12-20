using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record HomeRepeater(ActivityStation Station, int Count, string Heard, double Share);

public sealed partial class HomeViewModel : ViewModelBase
{
    public MainWindowViewModel Main { get; }
    public MapRegionFeed Regional => Main.Map.Regional;
    private readonly MapActivityFeed _feed;
    private string? _displayedRadio;
    private bool _usingDailyActivity;

    public HomeViewModel(MainWindowViewModel main)
    {
        Main = main;
        _feed = new MapActivityFeed(messages: true, Update);
    }

    [ObservableProperty] private string _received = "—";
    [ObservableProperty] private string _sent = "—";
    [ObservableProperty] private string _heard = "—";
    [ObservableProperty] private string _packets = "—";
    [ObservableProperty] private bool _hasRadio;
    [ObservableProperty] private IReadOnlyList<ConversationListItem> _recentChats = [];
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private IReadOnlyList<HomeRepeater> _stations = [];
    [ObservableProperty] private IReadOnlyList<MapRoute> _routes = [];
    [ObservableProperty] private IReadOnlyList<MapMarker> _markers = [];
    [ObservableProperty] private IReadOnlyList<MapPolyline> _lines = [];
    [ObservableProperty] private double _latitude;
    [ObservableProperty] private double _longitude;
    [ObservableProperty] private double _zoom = 4;
    [ObservableProperty] private bool _showMap;
    [ObservableProperty] private string _mapNote = "";
    public bool Metric => Core.Settings.Current.UseMetricUnits;

    public void Activate(bool resuming = false)
    {
        OnPropertyChanged(nameof(Metric));
        Main.Chats.ItemsUpdated -= RefreshChats;
        Main.Chats.ItemsUpdated += RefreshChats;
        RefreshChats();
        // A brief trip to the lock screen should not tear down the map while
        // loading a replacement snapshot. Never show another radio's history.
        if (!resuming || _displayedRadio == null || _displayedRadio != Core.RadioId)
            Update(null, "Loading local history…");
        Regional.Start();
        _feed.Start();
    }

    public void Deactivate()
    {
        Main.Chats.ItemsUpdated -= RefreshChats;
        _feed.Stop();
        Regional.Stop();
    }

    // Reuse the chat list's coalesced snapshots. Home has no separate polling or message query.
    internal static ConversationListItem[] PickChats(IEnumerable<ConversationListItem> items) =>
        items.Where(c => !c.IsMuted && (c.SortKey > 0 || c.IsPinned || c.IsUnread))
            .OrderByDescending(c => c.IsUnread)
            .ThenByDescending(c => c.SortKey)
            .Take(4).ToArray();

    private void RefreshChats()
    {
        var radio = Core.RadioId;
        HasRadio = radio != null;
        var next = radio != null && Main.Chats.ItemsRadioId == radio ? PickChats(Main.Chats.AllItems) : [];
        if (!RecentChats.SequenceEqual(next)) RecentChats = next;
    }

    [RelayCommand]
    private void OpenChat(ConversationListItem item)
    {
        if (Core.RadioId is not { } radio || Main.Chats.ItemsRadioId != radio || !RecentChats.Any(c => ReferenceEquals(c, item))) return;
        Main.OpenConversation(item.Key);
    }

    private void HideMap(string note)
    {
        ShowMap = false;
        Markers = [];
        Lines = [];
        MapNote = note;
    }

    private void Update(MapSnapshot? data, string notice)
    {
        _displayedRadio = data?.Radio;
        if (data is null)
        {
            RefreshChats();
            Received = Sent = Heard = Packets = "—";
            Status = notice;
            Routes = [];
            Stations = [];
            HideMap(notice);
            return;
        }
        var report = data.Activity;
        var repeaters = report.Rows.Where(r => r.Station.IsRepeater).ToArray();
        Heard = repeaters.Length.ToString("N0");
        Received = data.Messages.Rx.ToString("N0");
        Sent = data.Messages.Tx.ToString("N0");
        var packets = report.A.Counts.Total;
        Packets = packets.ToString("N0");
        Status = $"Updated {Time.FromMs(report.A.Window.EndMs - 1).LocalDateTime:t}";
        Stations = repeaters.Take(4).Select(r => new HomeRepeater(r.Station, r.A!.Total,
            Formatters.AgoMs(r.A.LastMs), 100d * r.A.Total / repeaters[0].A!.Total)).ToArray();
        Routes = data.Routes.Take(4).ToArray();

        if (!Core.Settings.Current.ShowMapPreviews)
        {
            HideMap("Map previews are off in Settings.");
            return;
        }
        var live = data.LiveStations.ToArray();
        var lines = data.LiveRoutes.Take(8).SelectMany(r => r.Segments("#058C95", thickness: 2)).ToArray();
        _usingDailyActivity = live.Length == 0 && lines.Length == 0;
        var rows = !_usingDailyActivity ? live : report.Rows.Where(r => r.Station.Located).ToArray();
        if (rows.Length == 0 && lines.Length == 0)
        {
            HideMap("Waiting for a station with a known location.");
            return;
        }
        var markers = rows.Select(r => new MapMarker
        {
            Id = r.Station.Key, Latitude = r.Station.Lat, Longitude = r.Station.Lon,
            Label = r.Station.Name, Kind = r.Station.IsRepeater ? MapMarkerKind.Repeater : MapMarkerKind.Chat,
            Color = live.Length > 0 ? "#007E85" : "#64748B"
        }).ToList();
        if (Core.SelfInfo is { } s && (s.Latitude != 0 || s.Longitude != 0))
            markers.Add(new MapMarker { Id = "self", Kind = MapMarkerKind.Self, Latitude = s.Latitude, Longitude = s.Longitude, Label = s.Name });
        var points = markers.Select(m => (Lat: m.Latitude, Lon: m.Longitude)).Concat(lines.SelectMany(l => l.Points)).ToArray();
        MapNote = _usingDailyActivity ? "Last 24 hours" : "Last 15 minutes";
        var north = points.Max(p => p.Lat);
        var south = points.Min(p => p.Lat);
        var east = points.Max(p => p.Lon);
        var west = points.Min(p => p.Lon);
        Longitude = (west + east) / 2;
        Latitude = (north + south) / 2;
        Zoom = Math.Min(12, MapMath.FitZoom(north, south, west, east, 280, 190, 24));
        Lines = lines;
        Markers = markers;
        ShowMap = true;
    }

    [RelayCommand] private void OpenChats() => Main.Navigate(Page.Chats);
    [RelayCommand] private void OpenRadio() => Main.Navigate(Page.Radio);
    [RelayCommand] private void OpenMap() => Main.Navigate(Page.Map);
    [RelayCommand] private void ViewActivity()
    {
        Main.Navigate(Page.Map);
        Main.Map.SelectPresetCommand.Execute(_usingDailyActivity ? MapPreset.Coverage : MapPreset.Live);
        if (ShowMap)
        {
            Main.Map.FitPoints(Markers.Select(m => (m.Latitude, m.Longitude)).Concat(Lines.SelectMany(l => l.Points)).ToArray());
        }
    }

    [RelayCommand]
    private Task OpenRepeater(HomeRepeater repeater)
    {
        var s = repeater.Station;
        if (s.Key.Length != 64 || !s.Key.All(Uri.IsHexDigit) || Core.RadioId is not { } radio) return Task.CompletedTask;
        return Guard(() => ContactProfile.OpenAsync(new ContactRecord
        {
            RadioId = radio, PublicKey = Convert.FromHexString(s.Key), Name = s.Name,
            Latitude = s.Lat, Longitude = s.Lon, Type = (int)MeshCore.ContactType.Repeater
        }));
    }

    [RelayCommand]
    private void OpenRoute(MapRoute route)
    {
        if (_displayedRadio != Core.RadioId || !Routes.Contains(route)) return;
        Main.Navigate(Page.Map);
        Main.Map.ShowPath(route.Route.Points.Where(p => p.Hash != null)
            .Select(p => Convert.FromHexString(p.Hash!)).ToList());
    }
}
