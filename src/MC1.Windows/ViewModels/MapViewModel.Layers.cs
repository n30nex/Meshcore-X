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
    [ObservableProperty] private bool _toolsOpen;
    private bool _resettingFilters;

    public bool ShowNodeFilters => IsExplore || ShowOtherNodes;
    public bool HasMapOptions => !ShowChat || !ShowRepeaters || !ShowRooms || !ShowDiscovered ||
        !ShowLabels || ShowRegional || (!IsExplore && ShowOtherNodes) || MixedLayers || HasFilterChips;

    public string MapSummary => HasPath ? PathSummary ?? "" : IsExplore ? Summary : ActivitySummary;

    [ObservableProperty] private bool _showOtherNodes;
    [ObservableProperty] private bool _showReturnToChat;
    [ObservableProperty] private bool _showHeat;
    [ObservableProperty] private bool _showLive;
    [ObservableProperty] private bool _showRecentPaths;
    [ObservableProperty] private bool _showRegional;
    [ObservableProperty] private IReadOnlyList<MapRoute> _routeChoices = [];
    [ObservableProperty] private MapRoute? _selectedRoute;
    [NotifyPropertyChangedFor(nameof(MapSummary))]
    [ObservableProperty] private string _activitySummary = "";
    [ObservableProperty] private IReadOnlyList<MapPolyline> _displayLines = [];
    [ObservableProperty] private IReadOnlyList<(double Lat, double Lon, int Weight)> _heatPoints = [];
    [ObservableProperty] private bool _canFitLayers;

    public MapPreset Preset => HasPath || ShowRecentPaths ? MapPreset.Paths :
        ShowHeat ? MapPreset.Coverage : ShowLive ? MapPreset.Live : MapPreset.Explore;
    public bool IsExplore => Preset == MapPreset.Explore;
    public bool IsLive => Preset == MapPreset.Live;
    public bool IsCoverage => Preset == MapPreset.Coverage;
    public bool IsPaths => Preset == MapPreset.Paths;
    public bool MixedLayers => ShowHeat && ShowLive;
    public bool HasRecentRoute => ShowRecentPaths && SelectedRoute != null && _snapshot is { } snapshot &&
        snapshot.Radio == Core.RadioId && _choicesRadio == snapshot.Radio;
    private bool NeedsActivity => !SurveyVisible && (ShowHeat || ShowLive || ShowRecentPaths);
    private bool _switchingPreset;
    partial void OnShowHeatChanged(bool value)
    {
        UpdateCoverageMode();
        LayersChanged();
    }
    partial void OnShowLiveChanged(bool value) => LayersChanged();
    partial void OnShowRecentPathsChanged(bool value) => LayersChanged();
    partial void OnLayersOpenChanged(bool value)
    {
        if (value) ToolsOpen = false;
        PointerText = "";
    }

    partial void OnToolsOpenChanged(bool value)
    {
        if (value) LayersOpen = false;
    }

    internal bool CloseOptions()
    {
        if (!LayersOpen && !ToolsOpen) return false;
        LayersOpen = ToolsOpen = false;
        return true;
    }

    [RelayCommand] private void ToggleTools() => ToolsOpen = !ToolsOpen;

    // Return to a clean version of the current mode. Preserve location, style,
    // the selected path and saved surveys. Batch contact filtering into one reload.
    [RelayCommand]
    private void ResetMapOptions()
    {
        _resettingFilters = true;
        try
        {
            ShowChat = ShowRepeaters = ShowRooms = ShowDiscovered = ShowLabels = true;
            if (HasFilterChips) Filter = new();
            ShowOtherNodes = ShowRegional = false;
            if (ShowHeat) ShowLive = false;
        }
        finally { _resettingFilters = false; }
        _persist.Trigger();
        UpdateFeeds();
        Reload();
    }

    partial void OnShowLabelsChanged(bool value) => OnPropertyChanged(nameof(HasMapOptions));
    partial void OnShowRegionalChanged(bool value)
    {
        OnPropertyChanged(nameof(HasMapOptions));
        if (!_resettingFilters && !_switchingPreset) UpdateFeeds();
    }
    partial void OnShowOtherNodesChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowNodeFilters));
        OnPropertyChanged(nameof(HasMapOptions));
        if (!_resettingFilters && !_switchingPreset) ComposeLayers();
    }
    partial void OnSelectedRouteChanged(MapRoute? value)
    {
        // Snapshot refresh keeps the selected route without moving a map the user has panned.
        if (_bindingRoutes || !ShowRecentPaths) return;
        ComposeLayers();
        if (HasRecentRoute && value != null)
            FitPoints(value.Route.Points.Where(p => p.Located).Select(p => p.Location).ToArray());
    }

    // A preset switches all activity layers in a single feed update.
    [RelayCommand]
    private void SelectPreset(MapPreset preset)
    {
        CloseOptions();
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
            // Optional overlays belong to the view where the user enabled them.
            ShowOtherNodes = ShowRegional = false;
            ShowLive = preset == MapPreset.Live;
            ShowHeat = preset == MapPreset.Coverage;
            ShowRecentPaths = preset == MapPreset.Paths && !HasPath;
            // A hidden selector can lose its value when the phone layout is rebound.
            if (ShowRecentPaths && SelectedRoute == null && _choicesRadio == Core.RadioId)
                SelectedRoute = RouteChoices.FirstOrDefault();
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
        OnPropertyChanged(nameof(MapSummary));
        OnPropertyChanged(nameof(HasMapOptions));
        OnPropertyChanged(nameof(ShowNodeFilters));
        if (!_resettingFilters) UpdateFeeds();
    }

    [RelayCommand] private void ReturnToChat() => _main.Navigate(Page.Chats);
    [RelayCommand] private void ToggleLayers() => LayersOpen = !LayersOpen;
    [RelayCommand] private void FitLayers() => FitPoints(_overlayPoints);
    internal PropagationViewModel? CreateReplay()
    {
        if (!HasRecentRoute || SelectedRoute?.Route is not { } route) return null;
        // A log path starts at the first relay. The sender cannot be inferred from that relay.
        var reception = new PropagationRoute("My radio", route.HeardAt,
            [new("Unknown sender", null, null), .. route.Points]);
        return new PropagationViewModel("Recent path", [reception]);
    }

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
        if (ShowRegional && !SurveyVisible) Regional.Start(ComposeLayers);
        else Regional.Stop();
        if (NeedsActivity)
        {
            if (_snapshot == null) ActivitySummary = "Loading local history…";
            _activity.SetRelayWindow(RelayVisible ? RelayDuration : null);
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
            var previous = data?.Radio == _choicesRadio ? SelectedRoute?.Route.Receiver : null;
            _bindingRoutes = true;
            try
            {
                _choicesRadio = data?.Radio;
                RouteChoices = data?.Routes ?? [];
                SelectedRoute = RouteChoices.FirstOrDefault(x => x.Route.Receiver == previous)
                    ?? RouteChoices.FirstOrDefault();
            }
            finally { _bindingRoutes = false; }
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
        if (SurveyVisible)
        {
            ComposeSurvey();
            return;
        }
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
            if (RelayVisible)
                summary.Add(ComposeRelays(data, markers, heat, points));
            else if (ShowHeat) summary.Add($"{data.Activity.A.Mapped:N0} mapped receptions · 24 h");
            if (ShowLive) summary.Add($"{data.LiveStations.Count():N0} stations · {data.LiveRoutes.Take(12).Count()} paths · 15 min");
            if (ShowRecentPaths)
            {
                summary.Add(data.Routes.Count switch
                {
                    0 => "No relayed paths in the last 24 hours.",
                    1 => "1 path · 24 h",
                    _ => $"{data.Routes.Count} paths · 24 h"
                });
                if (SelectedRoute is { } selectedPath && !selectedPath.Route.Points.SkipLast(1).Any(p => p.Located))
                    summary.Add("No known relay locations");
            }
            ActivitySummary = string.Join("   ·   ", summary);
            if (ShowHeat && !RelayVisible)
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
                if (existing?.Kind == MapMarkerKind.Self || existing?.Tag is CoverageNote) return;
                var marker = new MapMarker
                {
                    Id = existing?.Id ?? $"activity:{p.Lat},{p.Lon}", Label = existing?.Label ?? label,
                    Latitude = p.Lat, Longitude = p.Lon, Color = color,
                    Tag = existing?.Tag, Kind = existing?.Kind ?? MapMarkerKind.Hop,
                    Badge = badge
                };
                if (found) markers[i] = marker;
                else { byPosition.Add(p, markers.Count); markers.Add(marker); }
            }

            if (ShowLive)
            {
                foreach (var row in data.LiveStations)
                    Highlight((row.Station.Lat, row.Station.Lon), row.Station.Name, "RX", "#007E85");
                foreach (var route in data.LiveRoutes.Take(12))
                {
                    lines.AddRange(route.Segments("#007E85", thickness: 2));
                    foreach (var p in route.Route.Points.Where(p => p.Located))
                        Highlight(p.Location, p.Name, "RX", "#007E85");
                }
            }
            if (HasRecentRoute && SelectedRoute is { } routeChoice)
            {
                lines.AddRange(routeChoice.Segments("#008F8A", thickness: 4));
                var hops = routeChoice.Route.Points;
                for (var i = 0; i < hops.Count; i++)
                    if (hops[i].Located)
                        Highlight(hops[i].Location, hops[i].Name, (i + 1).ToString(), "#008F8A");
            }
        }
        OnPropertyChanged(nameof(HasRecentRoute));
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
