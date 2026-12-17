using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

/// <summary>A row always has a stable identity, even without a position or with a duplicate name.</summary>
public sealed class RegionalRepeater
{
    public BeaconNode Node { get; }
    public bool Recent { get; }
    public MapMarker? Marker { get; }
    public string Identity => Node.PublicKey[..8];
    public string Heard => $"{Formatters.Ago(Node.RegionLastHeard!.Value)}  ·  " +
        (Marker is null ? "No location" : $"{Node.KnownNeighborCount} neighbour{(Node.KnownNeighborCount == 1 ? "" : "s")}");
    public string Activity => $"Heard here {Node.RegionLastHeard!.Value.LocalDateTime:MMM d, HH:mm}  ·  " +
        $"{Node.KnownNeighborCount} known neighbours  ·  {Node.HeardIn.Count} region{(Node.HeardIn.Count == 1 ? "" : "s")}";
    public string Position => Marker is null ? "No advertised location" :
        FormattableString.Invariant($"{Marker.Latitude:0.00000}, {Marker.Longitude:0.00000}");

    internal RegionalRepeater(BeaconNode node, DateTimeOffset at)
    {
        Node = node;
        Recent = node.RegionLastHeard >= at.AddHours(-24);
        if (node.Latitude is { } lat && Math.Abs(lat) <= MapMath.MaxLatitude && node.Longitude is { } lon)
            Marker = new MapMarker
            {
                Id = node.PublicKey, Label = node.Name, Latitude = lat, Longitude = lon,
                Kind = MapMarkerKind.Repeater, Color = Recent ? "#007F82" : "#64748B", Tag = this
            };
    }
}

/// <summary>A single dialog owns its selection, public snapshot and cancellable requests.</summary>
public sealed partial class RegionalMapViewModel : ViewModelBase, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _pending;
    private IReadOnlyList<RegionalRepeater> _all = [];
    private bool _binding;
    private DateTimeOffset? _checked;
    internal Func<(double W, double H)>? ViewportSize { get; set; }

    [ObservableProperty] private IReadOnlyList<BeaconRegion> _regions = BeaconRegion.Offline;
    [ObservableProperty] private BeaconRegion? _region;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _footnote = "";
    [ObservableProperty] private string _mapHint = "";
    [ObservableProperty] private string _shortIdWarning = "";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _recentOnly;
    [ObservableProperty] private bool _unlocatedOnly;
    [ObservableProperty] private IReadOnlyList<RegionalRepeater> _rows = [];
    [ObservableProperty] private IReadOnlyList<MapMarker> _markers = [];
    [ObservableProperty] private MapMarker? _selectedMarker;
    [ObservableProperty] private RegionalRepeater? _selected;
    [ObservableProperty] private double _latitude = 56;
    [ObservableProperty] private double _longitude = -96;
    [ObservableProperty] private double _zoom = 3;
    public bool HasSelection => Selected is not null;
    public bool Metric => Core.Settings.Current.UseMetricUnits;

    public RegionalMapViewModel(string initial)
    {
        _region = Regions.FirstOrDefault(r => r.Code == initial);
        if (_region is null)
        {
            _region = new BeaconRegion(initial, "Selected region", "", null, null);
            _regions = [.. Regions, _region];
        }
        Fit();
    }

    internal Task StartAsync() => Task.WhenAll(DirectoryAsync(), Refresh());
    internal void Cancel() => _lifetime.Cancel();
    public void Dispose() { Cancel(); _lifetime.Dispose(); }

    private async Task DirectoryAsync()
    {
        var token = _lifetime.Token;
        try
        {
            var live = await new BeaconService().GetRegionsAsync(token);
            if (token.IsCancellationRequested || Region is not { } prior) return;
            _binding = true;
            try
            {
                Regions = live.Any(r => r.Code == prior.Code) ? live : [.. live, prior];
                Region = Regions.First(r => r.Code == prior.Code);
            }
            finally { _binding = false; }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (BeaconException) { /* Keep the built-in Canadian directory. */ }
    }

    partial void OnRegionChanged(BeaconRegion? value)
    {
        if (_binding || value is null || _lifetime.IsCancellationRequested) return;
        _all = [];
        _checked = null;
        Search = "";
        ApplyFilter();
        _ = Refresh();
    }

    [RelayCommand]
    private async Task Refresh()
    {
        if (Region is not { } region || _lifetime.IsCancellationRequested) return;
        _pending?.Cancel();
        using var source = _pending = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        Notice = "";
        Busy = true;
        try
        {
            var nodes = await new BeaconService(region.Code).GetRegionalRepeatersAsync(source.Token);
            source.Token.ThrowIfCancellationRequested();
            _checked = DateTimeOffset.Now;
            _all = nodes.Select(n => new RegionalRepeater(n, _checked.Value)).ToArray();
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (BeaconException ex)
        {
            if (!source.IsCancellationRequested)
                Notice = ex.Message + (_checked is not null ? " Showing previous results." : "");
        }
        finally
        {
            if (_pending == source)
            {
                _pending = null;
                Busy = false;
                ApplyFilter();
            }
        }
    }

    partial void OnSearchChanged(string value) => ApplyFilter();
    partial void OnRecentOnlyChanged(bool value) => ApplyFilter();
    partial void OnUnlocatedOnlyChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        var term = Search?.Trim() ?? "";
        var key = Selected?.Node.PublicKey;
        var rows = _all.Where(r => (!RecentOnly || r.Recent) && (!UnlocatedOnly || r.Marker is null)
            && (r.Node.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)
                || r.Node.PublicKey.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        Rows = rows;
        // Draw recent activity on top of older sightings in dense areas.
        Markers = rows.Reverse().Select(r => r.Marker).OfType<MapMarker>().ToArray();
        Selected = rows.FirstOrDefault(r => r.Node.PublicKey == key);
        Summary = _checked is null ? "Choose a region or refresh" :
            _all.Count == 0 ? $"No repeaters reported in {Region?.Code}" :
            rows.Length == 0 ? "No matches. Try clearing filters." :
            $"{rows.Length} of {_all.Count}  ·  {Markers.Count} mapped  ·  {rows.Length - Markers.Count} unlocated";
        Footnote = _checked is { } at ? $"Up to 800 repeaters  ·  Checked {at.LocalDateTime:HH:mm} local" : "";
        MapHint = _checked is null || Markers.Count > 0 ? "" : rows.Length == 0 ? Summary :
            "No advertised positions. Select a repeater from the list to see its paths.";
        Fit();
    }

    partial void OnSelectedMarkerChanged(MapMarker? value)
    {
        if (value is null && Selected?.Marker is null) return;
        Selected = value?.Tag as RegionalRepeater;
    }
    partial void OnSelectedChanged(RegionalRepeater? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        ShortIdWarning = "";
        if (value is not null)
        {
            var prefix = value.Node.PublicKey[..2];
            var count = _all.Count(r => r.Node.PublicKey.StartsWith(prefix, StringComparison.Ordinal));
            if (count > 1)
                ShortIdWarning = $"One-byte hop ID {prefix} matches {count} repeaters in this regional sample.";
        }
        SelectedMarker = value?.Marker;
        if (value?.Marker is not { } marker) return;
        Latitude = marker.Latitude;
        Longitude = marker.Longitude;
        Zoom = Math.Max(Zoom, 10);
    }

    [RelayCommand] private Task Inspect() => Selected is { } row && Region is { } region
        ? Guard(() => RegionalMapTools.InspectAsync(row.Node, region.Code)) : Task.CompletedTask;
    [RelayCommand] private void ZoomIn() => Zoom = Math.Min(19, Zoom + 1);
    [RelayCommand] private void ZoomOut() => Zoom = Math.Max(1, Zoom - 1);
    [RelayCommand]
    private void Fit()
    {
        if (Markers.Count == 0)
        {
            Latitude = Region?.Latitude ?? 56;
            Longitude = Region?.Longitude ?? -96;
            Zoom = Region?.Latitude is null ? 3 : 8;
            return;
        }
        var north = Markers.Max(m => m.Latitude);
        var south = Markers.Min(m => m.Latitude);
        var west = Markers.Min(m => m.Longitude);
        var east = Markers.Max(m => m.Longitude);
        var a = MapMath.ToPixel(north, west, 0);
        var b = MapMath.ToPixel(south, east, 0);
        (Latitude, Longitude) = MapMath.FromPixel((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0);
        var (w, h) = ViewportSize?.Invoke() ?? (680, 440);
        Zoom = Math.Min(13, MapMath.FitZoom(north, south, west, east, w > 0 ? w : 680, h > 0 ? h : 440, 64));
    }
}
