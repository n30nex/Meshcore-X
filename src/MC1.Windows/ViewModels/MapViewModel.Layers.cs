using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public enum MapPreset { Explore, Live, Coverage, Paths }

public sealed partial class MapViewModel
{
    private readonly MapActivityFeed _activity;
    private volatile bool _active; // Radio change notifications can arrive on a worker thread.
    private bool _bindingRoutes;
    private MapSnapshot? _snapshot;
    private IReadOnlyList<MapMarker> _baseMarkers = [];
    private HashSet<string> _blockedKeys = [];
    private IReadOnlyCollection<(double Lat, double Lon)> _overlayPoints = [];
    public MapRegionFeed Regional { get; } = new();

    [ObservableProperty] private bool _layersOpen;
    [ObservableProperty] private bool _showOtherNodes;
    [ObservableProperty] private bool _showReturnToChat;
    [ObservableProperty] private bool _showHeat;
    [ObservableProperty] private bool _showLive;
    [ObservableProperty] private bool _showComparison;
    [ObservableProperty] private bool _showRegional;
    [ObservableProperty] private IReadOnlyList<MapRoute> _routeChoices = [];
    [ObservableProperty] private MapRoute? _routeA;
    [ObservableProperty] private MapRoute? _routeB;
    [ObservableProperty] private string _activitySummary = "";
    [ObservableProperty] private string _comparisonSummary = "";
    [ObservableProperty] private IReadOnlyList<MapPolyline> _displayLines = [];
    [ObservableProperty] private IReadOnlyList<(double Lat, double Lon, int Weight)> _heatPoints = [];
    [ObservableProperty] private bool _canFitLayers;

    public MapPreset Preset => HasPath || ShowComparison ? MapPreset.Paths :
        ShowHeat ? MapPreset.Coverage : ShowLive ? MapPreset.Live : MapPreset.Explore;
    public bool IsExplore => Preset == MapPreset.Explore;
    public bool IsLive => Preset == MapPreset.Live;
    public bool IsCoverage => Preset == MapPreset.Coverage;
    public bool IsPaths => Preset == MapPreset.Paths;
    public bool MixedLayers => (ShowHeat && ShowLive) || (ShowComparison && (ShowHeat || ShowLive));
    public bool CanInspectRoutes => _choicesRadio != null && _choicesRadio == Core.RadioId && (RouteA != null || RouteB != null);
    private bool NeedsActivity => ShowHeat || ShowLive || ShowComparison;
    private bool _switchingPreset;
    partial void OnShowHeatChanged(bool value) => LayersChanged();
    partial void OnShowLiveChanged(bool value) => LayersChanged();
    partial void OnShowComparisonChanged(bool value) => LayersChanged();
    partial void OnLayersOpenChanged(bool value) => PointerText = "";
    partial void OnShowRegionalChanged(bool value) => UpdateFeeds();
    partial void OnShowOtherNodesChanged(bool value) => ComposeLayers();
    partial void OnRouteAChanged(MapRoute? value) { if (!_bindingRoutes) ComposeLayers(); }
    partial void OnRouteBChanged(MapRoute? value) { if (!_bindingRoutes) ComposeLayers(); }

    // Advanced layers may be combined, including by callers such as Home.
    // Selecting a preset deliberately returns to one activity layer in a single feed update.
    [RelayCommand]
    private void SelectPreset(MapPreset preset)
    {
        LayersOpen = false;
        SelectedMarker = null;
        var hadFocus = HasPath || _pin != null;
        ResetPath();
        SetActivityLayers(preset);
        if (hadFocus) Reload();
    }

    private void SetActivityLayers(MapPreset preset)
    {
        _switchingPreset = true;
        try
        {
            ShowLive = preset == MapPreset.Live;
            ShowHeat = preset == MapPreset.Coverage;
            ShowComparison = preset == MapPreset.Paths && !HasPath;
        }
        finally { _switchingPreset = false; }
        LayersChanged();
    }

    private void LayersChanged()
    {
        if (_switchingPreset) return;
        OnPropertyChanged(nameof(Preset));
        OnPropertyChanged(nameof(IsExplore));
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsCoverage));
        OnPropertyChanged(nameof(IsPaths));
        OnPropertyChanged(nameof(MixedLayers));
        UpdateFeeds();
    }

    [RelayCommand] private void ReturnToChat() => _main.Navigate(Page.Chats);
    [RelayCommand] private void ToggleLayers() => LayersOpen = !LayersOpen;
    [RelayCommand] private void FitLayers() => FitPoints(_overlayPoints);
    private IEnumerable<MapRoute> SelectedRoutes =>
        new[] { RouteA, RouteB }.OfType<MapRoute>().Distinct();
    [RelayCommand] private Task InspectComparison() => !CanInspectRoutes ? Task.CompletedTask :
        Guard(() => MapLabTools.InspectAsync(SelectedRoutes.Select(r => r.Route).ToArray()));

    [RelayCommand]
    private Task ReplayRoutes() => Guard(async () =>
    {
        if (!CanInspectRoutes) return;
        // A log path starts at the first relay. The sender cannot be inferred from that relay.
        var routes = SelectedRoutes.Select(r => new PropagationRoute(
            r == RouteA ? "My radio · A" : "My radio · B", r.Route.HeardAt,
            [new("Unknown sender", null, null), .. r.Route.Points])).ToList();
        var replay = new PropagationViewModel("Recent paths · independent receptions", routes);
        await AppHost.Dialogs.ShowDialog(replay, "Replay paths", 980, 690);
    });

    public void OnHidden()
    {
        if (!_active) return;
        _active = false;
        _filterClock.Stop();
        _activity.Stop();
        if (ShowRegional) Regional.Stop();
        _snapshot = null;
    }

    private void UpdateFeeds()
    {
        if (!_active) return;
        // The activity feed stops while hidden. Only retain selections for the same radio.
        if (_choicesRadio is not null && _choicesRadio != Core.RadioId)
            UpdateActivity(null, "");
        if (ShowRegional) Regional.Start(ComposeLayers);
        else Regional.Stop();
        if (NeedsActivity)
        {
            if (_snapshot == null) ActivitySummary = "Loading local history…";
            _activity.Start();
        }
        else
        {
            _activity.Stop();
            _snapshot = null;
            ActivitySummary = "";
        }
        ComposeLayers();
    }

    private void UpdateActivity(MapSnapshot? data, string notice)
    {
        _snapshot = data;
        ActivitySummary = notice;
        if (data?.Radio != _choicesRadio || !SameChoices(data?.Routes ?? []))
        {
            var a = data?.Radio == _choicesRadio ? RouteA?.Route.Receiver : null;
            var b = data?.Radio == _choicesRadio ? RouteB?.Route.Receiver : null;
            _bindingRoutes = true;
            _choicesRadio = data?.Radio;
            RouteChoices = data?.Routes ?? [];
            RouteA = RouteChoices.FirstOrDefault(x => x.Route.Receiver == a) ?? RouteChoices.FirstOrDefault();
            RouteB = RouteChoices.FirstOrDefault(x => x.Route.Receiver == b && x != RouteA)
                ?? RouteChoices.FirstOrDefault(x => x != RouteA);
            _bindingRoutes = false;
        }
        ComposeLayers();
    }

    private string? _choicesRadio;
    private bool SameChoices(IReadOnlyList<MapRoute> routes) =>
        routes.Count == RouteChoices.Count && routes.Zip(RouteChoices).All(pair =>
            pair.First.Route.HeardAt == pair.Second.Route.HeardAt &&
            pair.First.Route.Points.SequenceEqual(pair.Second.Route.Points));

    // Recompose from the local marker snapshot without querying contacts on each activity refresh.
    private void ComposeLayers()
    {
        var selected = SelectedMarker?.Id;
        var markers = _baseMarkers.ToList();
        var lines = new List<MapPolyline>();
        var points = new HashSet<(double Lat, double Lon)>();
        var visibleNodes = new HashSet<(double Lat, double Lon)>();
        if (ShowRegional && Regional.Enabled && Regional.Region == BeaconViewModel.CurrentRegion)
        {
            var local = markers.Select(m => m.Tag switch
            {
                ContactRecord c => c.PublicKeyHex, DiscoveredNodeRecord d => d.PublicKeyHex, _ => null
            }).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var row in Regional.Rows)
            {
                if (row.Marker is not { } marker || _blockedKeys.Contains(marker.Id)) continue;
                points.Add((marker.Latitude, marker.Longitude));
                visibleNodes.Add((marker.Latitude, marker.Longitude));
                if (!local.Contains(marker.Id)) markers.Add(marker);
            }
        }
        var heat = new List<(double, double, int)>();
        if (_snapshot is { } data && data.Radio == Core.RadioId)
        {
            var summary = new List<string>();
            if (ShowHeat) summary.Add($"{data.Activity.A.Mapped:N0} mapped receptions · 24 h");
            if (ShowLive) summary.Add($"{data.LiveStations.Count():N0} stations · {data.LiveRoutes.Take(12).Count()} paths · 15 min");
            if (ShowComparison && !MixedLayers && data.Routes.Count > 0) summary.Add("Recent paths · 24 h");
            ActivitySummary = string.Join("   ·   ", summary);
            if (ShowHeat)
                foreach (var row in data.Activity.Rows.Where(r => r.Station.Located))
                {
                    heat.Add((row.Station.Lat, row.Station.Lon, row.A!.Total));
                    points.Add((row.Station.Lat, row.Station.Lon));
                }
            var byPosition = new Dictionary<(double, double), int>();
            for (var i = 0; i < markers.Count; i++)
                byPosition.TryAdd((markers[i].Latitude, markers[i].Longitude), i);

            void Highlight((double Lat, double Lon) p, string label, string badge, string color)
            {
                points.Add(p);
                visibleNodes.Add(p);
                bool found = byPosition.TryGetValue(p, out var i);
                var existing = found ? markers[i] : null;
                if (existing?.Kind == MapMarkerKind.Self) return;
                var marker = new MapMarker
                {
                    Id = existing?.Id ?? $"activity:{p.Lat},{p.Lon}", Label = existing?.Label ?? label,
                    Latitude = p.Lat, Longitude = p.Lon, Color = color,
                    Tag = existing?.Tag, Kind = existing?.Kind ?? MapMarkerKind.Hop,
                    Badge = badge == "B" && existing?.Badge == "A" ? "A+B" : badge
                };
                if (found) markers[i] = marker;
                else { byPosition.Add(p, markers.Count); markers.Add(marker); }
            }

            void Draw(MapRoute route, string badge, string color, bool dashed, double width)
            {
                lines.AddRange(route.Segments(color, dashed, width));
                foreach (var p in route.Route.Points.Where(p => p.Located))
                    Highlight(p.Location, p.Name, badge, color);
            }

            if (ShowLive)
            {
                foreach (var row in data.LiveStations)
                    Highlight((row.Station.Lat, row.Station.Lon), row.Station.Name, "RX", "#007E85");
                foreach (var route in data.LiveRoutes.Take(12)) Draw(route, "RX", "#007E85", false, 2);
            }
            if (ShowComparison)
            {
                if (RouteA != null) Draw(RouteA, "A", "#008F8A", false, 6);
                if (RouteB != null && RouteB != RouteA) Draw(RouteB, "B", "#D85D0A", true, 2.5);
                ComparisonSummary = RouteChoices.Count switch
                {
                    0 => "No relayed paths in the last 24 hours.",
                    1 => "Only one recent path.",
                    _ when RouteA == RouteB => "Select two different routes.",
                    _ => "Solid A · Dashed B · Gaps are unknown hops."
                };
            }
            else ComparisonSummary = "";
        }
        else ComparisonSummary = "";
        OnPropertyChanged(nameof(CanInspectRoutes));
        if (HasPath && _pathForInspection is { } path)
            foreach (var hop in path.Points.Where(p => p.Located))
            {
                points.Add(hop.Location);
                visibleNodes.Add(hop.Location);
            }
        if (!IsExplore && !ShowOtherNodes)
            markers.RemoveAll(m => m.Kind is not (MapMarkerKind.Self or MapMarkerKind.Hop or MapMarkerKind.Pin)
                && !visibleNodes.Contains((m.Latitude, m.Longitude)));
        HeatPoints = heat;
        DisplayLines = [.. lines, .. Lines];
        Markers = markers;
        if (selected != null) SelectedMarker = markers.FirstOrDefault(m => m.Id == selected);
        _overlayPoints = points;
        CanFitLayers = points.Count > 0;
    }
}
