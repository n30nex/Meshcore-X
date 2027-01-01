using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record HomeRepeater(ActivityStation Station, int Count, string Heard, double Share)
{
    public string AccessibleName => $"{Station.Name}, {Heard}, {Count:N0} last hops, {Share:0.#}% of highest count";
}
public sealed record HomeHour(int Count, double Height, string Description);

public sealed partial class HomeViewModel : ViewModelBase
{
    public MainWindowViewModel Main { get; }
    public RepeaterWatchViewModel Watch { get; } = new();
    public MapRegionFeed Regional => Main.Map.Regional;
    private readonly MapActivityFeed _feed;
    private string? _displayedRadio;
    private bool _usingDailyActivity;
    [ObservableProperty] private string _liveStations = "—";
    [ObservableProperty] private string _livePackets = "—";
    [ObservableProperty] private string _newStations = "—";
    [ObservableProperty] private string _pulseChange = "";
    [ObservableProperty] private string _pulseHint = "";
    [ObservableProperty] private string _dailySummary = "";

    [RelayCommand] private void ExploreNetwork(string section) => Main.Tools.OpenNetwork(section);
    [RelayCommand] private void ExploreStation(HomeRepeater item)
    {
        if (_displayedRadio == Core.RadioId && Stations.Contains(item))
            Main.Tools.OpenNetwork("Stations", item.Station.Key);
    }

    public HomeViewModel(MainWindowViewModel main)
    {
        Main = main;
        _feed = new MapActivityFeed(messages: true, Update);
        InitializeDashboard();
    }

    [ObservableProperty] private string _received = "—";
    [ObservableProperty] private string _sent = "—";
    [ObservableProperty] private string _heard = "—";
    [ObservableProperty] private string _packets = "—";
    [ObservableProperty] private IReadOnlyList<HomeHour> _hours = [];
    [ObservableProperty] private string _lastHeard = "";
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
        _activeHome = true;
        Watch.Activate();
        RefreshAway();
        OnPropertyChanged(nameof(Metric));
        Main.Chats.ItemsUpdated -= RefreshChats;
        Main.Chats.ItemsUpdated += RefreshChats;
        RefreshChats();
        // A brief trip to the lock screen should not tear down the map while
        // loading a replacement snapshot. Never show another radio's history.
        if (!resuming || _displayedRadio == null || _displayedRadio != Core.RadioId)
            Update(null, L.T("Loading local history…"));
        Regional.Start(RefreshRegion);
        RefreshRegion();
        _feed.Start();
    }

    public void Deactivate()
    {
        _activeHome = false;
        StopPulse();
        Main.Chats.ItemsUpdated -= RefreshChats;
        Watch.Deactivate();
        _feed.Stop();
        Regional.Stop();
    }

    private bool _preferRecent;
    [ObservableProperty] private bool _hasCatchUp;
    [ObservableProperty] private bool _catchingUp;
    [ObservableProperty] private string _chatCardTitle = L.T("Recent chats");
    [ObservableProperty] private string _chatCardAction = L.T("Catch up");

    [RelayCommand]
    private void SwitchChatCard()
    {
        _preferRecent = !_preferRecent;
        RefreshChats();
    }

    internal static IOrderedEnumerable<ConversationListItem> UnreadQueue(IEnumerable<ConversationListItem> items) =>
        items.Where(c => c.HasUnreadActive)
             .OrderByDescending(c => c.HasMentions)
             .ThenByDescending(c => c.Kind == ChatFilter.Direct)
             .ThenByDescending(c => c.SortKey);

    // Reuse the chat list's coalesced snapshots. Home has no separate polling or message query.
    internal static ConversationListItem[] PickChats(IEnumerable<ConversationListItem> items) =>
        items.Where(c => !c.IsMuted && (c.SortKey > 0 || c.IsPinned || c.IsUnread))
            .OrderByDescending(c => c.IsUnread)
            .ThenByDescending(c => c.HasMentions)
            .ThenByDescending(c => c.IsUnread && c.Kind == ChatFilter.Direct)
            .ThenByDescending(c => c.SortKey)
            .Take(4).ToArray();

    private void RefreshChats()
    {
        var radio = Core.RadioId;
        HasRadio = radio != null;
        var items = radio != null && Main.Chats.ItemsRadioId == radio ? Main.Chats.AllItems : [];
        HasCatchUp = items.Any(c => c.HasUnreadActive);
        if (!HasCatchUp) _preferRecent = false;
        CatchingUp = HasCatchUp && !_preferRecent;
        ChatCardTitle = CatchingUp ? L.T("Catch up") : L.T("Recent chats");
        ChatCardAction = CatchingUp ? L.T("Recent") : L.T("Catch up");
        var next = CatchingUp ? UnreadQueue(items).Take(4).ToArray() :
            _preferRecent ? items.Where(c => !c.IsMuted && (c.SortKey > 0 || c.IsPinned || c.IsUnread))
                .OrderByDescending(c => c.SortKey).Take(4).ToArray() : PickChats(items);
        if (!RecentChats.SequenceEqual(next)) RecentChats = next;
        UpdateAwayChats();
        RefreshBriefing();
    }

    [RelayCommand]
    private void OpenChat(ConversationListItem item)
    {
        if (Core.RadioId is not { } radio || Main.Chats.ItemsRadioId != radio || !RecentChats.Any(c => ReferenceEquals(c, item))) return;
        if (CatchingUp && item.HasUnreadActive) Main.Chats.BeginCatchUp(radio, item.Key);
        else Main.OpenConversation(item.Key);
    }

    private void HideMap(string note)
    {
        ShowMap = false;
        Markers = [];
        Lines = [];
        MapNote = note;
    }

    // Snapshots recreate point lists even when the last paths have not changed.
    // Retain the controls (and keyboard focus), but never reuse rows across radios.
    internal void UpdateRows(string? radio, IReadOnlyList<HomeRepeater> stations, IReadOnlyList<MapRoute> routes)
    {
        var changed = _displayedRadio != radio;
        _displayedRadio = radio;
        if (changed || !Stations.SequenceEqual(stations)) Stations = stations;
        if (changed || !SameRoutes(Routes, routes)) Routes = routes;
    }

    private static bool SameRoutes(IReadOnlyList<MapRoute> current, IReadOnlyList<MapRoute> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i].Route;
            var b = next[i].Route;
            if (a.HeardAt != b.HeardAt || a.Receiver != b.Receiver || !a.Points.SequenceEqual(b.Points))
                return false;
        }
        return true;
    }

    private void Update(MapSnapshot? data, string notice)
    {
        Watch.Update(data);
        RefreshAway();
        UpdateHealth(data);
        ResetInsights(data);
        if (data is null)
        {
            RefreshChats();
            Received = Sent = Heard = Packets = "—";
            Hours = [];
            LiveStations = LivePackets = NewStations = "—";
            PulseChange = PulseHint = DailySummary = "";
            LastHeard = "";
            Status = notice;
            UpdateRows(null, [], []);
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
        LivePackets = data.Pulse.Packets.ToString("N0");
        LiveStations = data.Pulse.Active.ToString("N0");
        NewStations = data.Pulse.NewNodes.ToString("N0");
        PulseChange = !Core.Settings.Current.RxLogEnabled ? L.T("RX log off") :
            data.Pulse.Trend;
        PulseHint = L.F("Local RX log · {0:N0} packets in the preceding 15 minutes", data.Pulse.Previous);
        DailySummary = L.F("{0} received · {1} sent · {2} repeaters", Received, Sent, Heard);
        LastHeard = !Core.Settings.Current.RxLogEnabled ? L.T("RX log off") : packets == 0 ? L.T("No packets yet") : L.F("Last heard {0}", Formatters.AgoMs(report.A.Counts.LastMs));
        var hourly = report.A.HourlyPackets;
        var peak = Math.Max(1, hourly.DefaultIfEmpty().Max());
        var next = hourly.Select((count, i) =>
        {
            var from = Time.FromMs(report.A.Window.StartMs + i * 3_600_000L);
            return new HomeHour(count, count == 0 ? 0 : Math.Max(3, count * 30d / peak),
                $"{from.LocalDateTime:t} – {from.AddHours(1).LocalDateTime:t} · " + L.Plural(count, "{0:N0} packet", "{0:N0} packets"));
        }).ToArray();
        if (!Hours.SequenceEqual(next)) Hours = next;
        Status = L.F("Updated {0:t}", Time.FromMs(report.A.Window.EndMs - 1).LocalDateTime);
        var stations = repeaters.Take(4).Select(r => new HomeRepeater(r.Station, r.A!.Total,
            Formatters.AgoMs(r.A.LastMs), 100d * r.A.Total / repeaters[0].A!.Total)).ToArray();
        UpdateRows(data.Radio, stations, data.Routes.Take(4).ToArray());

        if (!Core.Settings.Current.ShowMapPreviews)
        {
            HideMap(L.T("Map previews are off in Settings."));
            return;
        }
        if (Main.Carto.ShowHome)
        {
            HideMap("");
            return;
        }
        var live = data.LiveStations.ToArray();
        var lines = data.LiveRoutes.Take(8).SelectMany(r => r.Segments("#058C95", thickness: 2)).ToArray();
        _usingDailyActivity = live.Length == 0 && lines.Length == 0;
        var rows = !_usingDailyActivity ? live : report.Rows.Where(r => r.Station.Located).ToArray();
        if (rows.Length == 0 && lines.Length == 0)
        {
            HideMap(L.T("No known locations yet."));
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
        MapNote = _usingDailyActivity ? L.T("Last 24 hours") : L.T("Last 15 minutes");
        var north = points.Max(p => p.Lat);
        var south = points.Min(p => p.Lat);
        var east = points.Max(p => p.Lon);
        var west = points.Min(p => p.Lon);
        Longitude = (west + east) / 2;
        Latitude = (north + south) / 2;
        // Leave room for marker radii and two lines of attribution on a narrow map.
        Zoom = Math.Min(12, MapMath.FitZoom(north, south, west, east, 280, 162, 44));
        Lines = lines;
        Markers = markers;
        ShowMap = true;
    }

    [RelayCommand] private void OpenChats() => Main.Navigate(Page.Chats);
    [RelayCommand]
    private void OpenLog()
    {
        if (Core.RadioId is null) return;
        Main.Tools.OpenRxLog();
        Main.Navigate(Page.Tools);
    }
    [RelayCommand] private void OpenSavedChats() => Main.Navigate(Page.Chats);
    [RelayCommand] private void StartCatchUp()
    {
        if (Core.RadioId is { } id && Main.Chats.ItemsRadioId == id) Main.Chats.BeginCatchUp(id);
    }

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
