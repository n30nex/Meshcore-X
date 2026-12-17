using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record PropagationRoute(string Receiver, DateTimeOffset HeardAt, IReadOnlyList<PropagationPoint> Points);

public sealed record PropagationPoint(string Name, double? Latitude, double? Longitude)
{
    // The radio uses (0,0) when it has no position.
    internal bool Located => Latitude is >= -MapMath.MaxLatitude and <= MapMath.MaxLatitude &&
                             Longitude is >= -180 and <= 180 && (Latitude != 0 || Longitude != 0);
    internal (double Lat, double Lon) Location => (Latitude!.Value, Longitude!.Value);
    internal bool ConnectsTo(PropagationPoint next) =>
        Located && next.Located && Math.Abs(Location.Lon - next.Location.Lon) <= 180;
}

public sealed record PropagationEntry(string Receiver, string Clock, string Delay, string Summary);

public sealed partial class PropagationStep(string role, string name, string location) : ObservableObject
{
    public string Role { get; } = role;
    public string Name { get; } = name;
    public string Location { get; } = location;
    [ObservableProperty] private bool _active;
}

/// <summary>Playback follows observed arrivals. Only the receiver times are measured.</summary>
public sealed partial class PropagationViewModel : ObservableObject
{
    private readonly PropagationRoute[] _routes;
    private readonly double[] _ends;
    private double _position;
    private int _index = -1;

    public PropagationViewModel(string title, IReadOnlyList<PropagationRoute> routes)
    {
        Title = title;
        // Freeze each path as well as the list. A live feed may update the caller's collections during replay.
        _routes = routes.OrderBy(r => r.HeardAt).Select(r => r with { Points = r.Points.ToArray() }).ToArray();
        _ends = new double[_routes.Length];
        var items = new List<PropagationEntry>();
        double elapsed = 0;
        for (var i = 0; i < _routes.Length; i++)
        {
            var route = _routes[i];
            var delay = route.HeardAt - _routes[0].HeardAt;
            var gap = i == 0 ? TimeSpan.Zero : route.HeardAt - _routes[i - 1].HeardAt;
            // Keep near-simultaneous copies individually inspectable and compress long idle periods.
            elapsed += Math.Clamp(1.1 + route.Points.Count * 0.16, 1.5, 3.5) + Math.Min(1.5, gap.TotalSeconds);
            _ends[i] = elapsed;
            var hops = route.Points.Count - 2;
            var summary = hops switch { < 0 => "No path", 0 => "No relays", 1 => "1 relay", _ => $"{hops} relays" };
            var missing = route.Points.Count(p => !p.Located);
            if (missing > 0) summary += $"  ·  {missing} unplaced";
            items.Add(new(route.Receiver, route.HeardAt.ToLocalTime().ToString("HH:mm:ss.fff"),
                i == 0 ? "First" : delay.TotalSeconds < 1 ? $"+{delay.TotalMilliseconds:0} ms" : $"+{delay.TotalSeconds:0.###} s", summary));
        }
        Entries = items;
        AllLocated = _routes.SelectMany(r => r.Points).Where(p => p.Located).DistinctBy(p => p.Location).ToArray();
        if (HasRoutes) Seek(0);
    }

    public string Title { get; }
    public IReadOnlyList<PropagationEntry> Entries { get; }
    public bool HasRoutes => _routes.Length > 0;
    public double Duration => HasRoutes ? _ends[^1] : 1;
    internal PropagationPoint[] AllLocated { get; }
    internal IReadOnlyList<PropagationPoint> Points => _index < 0 ? [] : _routes[_index].Points;
    internal double Progress { get; private set; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PlayText))] private bool _playing;
    [ObservableProperty] private bool _trail = true;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowMap))] private bool _schematic;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowMap))] private bool _hasLocations;
    [ObservableProperty] private string _receiver = "";
    [ObservableProperty] private string _arrival = "";
    [ObservableProperty] private string _counter = "";
    [ObservableProperty] private string _path = "";
    [ObservableProperty] private IReadOnlyList<MapMarker> _markers = [];
    [ObservableProperty] private IReadOnlyList<MapPolyline> _lines = [];
    [ObservableProperty] private IReadOnlyList<PropagationStep> _steps = [];
    public bool ShowMap => HasLocations && !Schematic;
    public string PlayText => Playing ? "Pause" : _position >= Duration ? "Replay" : "Play";

    public double Position
    {
        get => _position;
        set
        {
            if (HasRoutes && double.IsFinite(value) && value != _position)
            {
                Playing = false;
                Seek(Math.Clamp(value, 0, Duration));
            }
        }
    }

    public int SelectedIndex
    {
        get => _index;
        set
        {
            if (value == _index || value < 0 || value >= _routes.Length) return;
            Playing = false;
            Seek(_ends[value]);
        }
    }

    [RelayCommand]
    private void TogglePlayback()
    {
        if (!HasRoutes) return;
        if (!Playing && Position >= Duration) Seek(0);
        Playing = !Playing;
    }

    private bool HasPrevious => _index > 0;
    private bool HasNext => _index + 1 < Entries.Count;
    [RelayCommand(CanExecute = nameof(HasPrevious))] private void Previous() => SelectedIndex = _index - 1;
    [RelayCommand(CanExecute = nameof(HasNext))] private void Next() => SelectedIndex = _index + 1;

    internal void Advance(double seconds)
    {
        if (!Playing || !HasRoutes || !double.IsFinite(seconds) || seconds <= 0) return;
        Seek(Math.Min(Duration, Position + seconds));
        if (Position >= Duration) Playing = false;
    }

    private void Seek(double time)
    {
        _position = time;
        var index = Array.BinarySearch(_ends, time);
        if (index < 0) index = ~index;
        var start = index == 0 ? 0 : _ends[index - 1];
        Progress = Math.Clamp((time - start) / (_ends[index] - start), 0, 1);
        if (_index != index)
        {
            _index = index;
            var entry = Entries[index];
            Receiver = entry.Receiver;
            Counter = $"{index + 1} / {Entries.Count}";
            Arrival = $"{_routes[index].HeardAt.ToLocalTime():MMM d, HH:mm:ss.fff}  ·  {entry.Delay}  ·  {entry.Summary}";
            Path = string.Join("  ›  ", Points.Select(p => p.Located ? p.Name : $"{p.Name} (?)"));
            if (Points.Count == 0) Path = "No route recorded";
            Steps = Points.Select((p, i) => new PropagationStep(
                i == Points.Count - 1 ? "Receiver" : i == 0 ? "Sender" : $"Relay {i}", p.Name,
                p.Located ? $"{p.Location.Lat:F4}, {p.Location.Lon:F4}" : "Position unknown")).ToList();
            HasLocations = Points.Any(p => p.Located);
            BuildMap();
            OnPropertyChanged(nameof(SelectedIndex));
            PreviousCommand.NotifyCanExecuteChanged();
            NextCommand.NotifyCanExecuteChanged();
        }
        var active = (int)Math.Round(Progress * (Steps.Count - 1));
        for (int i = 0; i < Steps.Count; i++) Steps[i].Active = i == active;
        OnPropertyChanged(nameof(Position));
        if (!Playing) OnPropertyChanged(nameof(PlayText));
    }

    partial void OnTrailChanged(bool value) => BuildMap();

    private void BuildMap()
    {
        if (!HasLocations) { Lines = []; Markers = []; return; }
        var lines = new List<MapPolyline>();
        var drawn = new HashSet<((double, double), (double, double))>();
        for (var i = Trail ? 0 : _index; i <= _index; i++)
        {
            var points = _routes[i].Points;
            for (int j = 1; j < points.Count; j++)
            {
                var a = points[j - 1];
                var b = points[j];
                if (!a.ConnectsTo(b)) continue; // Never bridge a missing relay.
                var active = i == _index;
                if (!active && !drawn.Add((a.Location, b.Location))) continue;
                lines.Add(new MapPolyline
                {
                    Points = [a.Location, b.Location], Color = active ? "#2463EB" : "#8395AF",
                    Thickness = active ? 3.8 : 1.5, Dashed = !active
                });
            }
        }
        Lines = lines;
        var markers = new List<MapMarker>();
        for (int i = 0; i < Points.Count; i++)
        {
            var point = Points[i];
            if (!point.Located) continue;
            var receiver = i == Points.Count - 1;
            markers.Add(new MapMarker
            {
                Id = $"observation-{_index}-{i}", Latitude = point.Location.Lat, Longitude = point.Location.Lon,
                Label = point.Name, Kind = receiver ? MapMarkerKind.Self : i == 0 ? MapMarkerKind.Chat : MapMarkerKind.Hop,
                Color = receiver ? "#00856A" : i == 0 ? "#B45309" : "#2463EB",
                Badge = receiver ? "RX" : i == 0 ? "TX" : i.ToString()
            });
        }
        Markers = markers;
    }
}
