using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record PropagationRoute(string Receiver, DateTimeOffset HeardAt, IReadOnlyList<PropagationPoint> Points);

public sealed record PropagationPoint(string Name, double? Latitude, double? Longitude)
{
    public string? Hash { get; init; }
    internal ReceptionHop? Profile { get; init; }
    internal bool Trace { get; init; }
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
    private readonly MapPolyline[] _trailLines;
    private readonly int[] _trailCounts;
    private PropagationStep? _activeStep;
    private double _position;
    private int _index = -1;

    public PropagationViewModel(string title, IReadOnlyList<PropagationRoute> routes)
    {
        Title = title;
        // Freeze each path as well as the list. A live feed may update the caller's collections during replay.
        _routes = routes.OrderBy(r => r.HeardAt).Select(r => r with { Points = r.Points.ToArray() }).ToArray();
        _ends = new double[_routes.Length];
        _trailCounts = new int[_routes.Length];
        var trailLines = new List<MapPolyline>();
        var seen = new HashSet<((double, double), (double, double))>();
        var items = new List<PropagationEntry>();
        double elapsed = 0;
        for (var i = 0; i < _routes.Length; i++)
        {
            var route = _routes[i];
            // Each earlier segment is drawn once in first-seen order. A prefix of this
            // list represents the trail at any seek position, including backward scrubs.
            _trailCounts[i] = trailLines.Count;
            if (i < _routes.Length - 1)
                AddSegments(route.Points, trailLines, seen);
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
        _trailLines = trailLines.ToArray();
        Entries = items;
        AllLocated = _routes.SelectMany(r => r.Points).Where(p => p.Located).DistinctBy(p => p.Location).ToArray();
        if (HasRoutes) Seek(0);
    }

    public string Title { get; }
    [RelayCommand]
    private Task Inspect()
    {
        Playing = false;
        return MapLabTools.InspectAsync(_index < 0 ? _routes : [_routes[_index], .. _routes.Where((_, i) => i != _index)]);
    }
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

    [ObservableProperty, NotifyPropertyChangedFor(nameof(SpeedText))]
    private double _speed = 1;
    public string SpeedText => $"{Speed:0.#}×";

    [RelayCommand]
    private void CycleSpeed() => Speed = Speed switch { 1 => 2, 2 => 4, 4 => .5, _ => 1 };

    internal void Advance(double seconds)
    {
        if (!Playing || !HasRoutes || !double.IsFinite(seconds) || seconds <= 0) return;
        Seek(Math.Min(Duration, Position + seconds * Speed));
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
                i == Points.Count - 1 ? L.T("Receiver") : i == 0 ? L.T("Sender") : L.F("Relay {0}", i), p.Name,
                i == Points.Count - 1 ? L.F("Received at {0}", entry.Clock) :
                p.Located ? $"{p.Location.Lat:F4}, {p.Location.Lon:F4}" : "")).ToList();
            HasLocations = Points.Any(p => p.Located);
            BuildMap();
            OnPropertyChanged(nameof(SelectedIndex));
            PreviousCommand.NotifyCanExecuteChanged();
            NextCommand.NotifyCanExecuteChanged();
        }
        var active = Steps.Count == 0 ? null : Steps[(int)Math.Round(Progress * (Steps.Count - 1))];
        if (_activeStep != active)
        {
            if (_activeStep is not null) _activeStep.Active = false;
            _activeStep = active;
            if (active is not null) active.Active = true;
        }
        OnPropertyChanged(nameof(Position));
        if (!Playing) OnPropertyChanged(nameof(PlayText));
    }

    partial void OnTrailChanged(bool value) => BuildMap();

    private static void AddSegments(IReadOnlyList<PropagationPoint> points, List<MapPolyline> lines,
        HashSet<((double, double), (double, double))>? seen = null)
    {
        var active = seen is null;
        for (var j = 1; j < points.Count; j++)
        {
            var a = points[j - 1];
            var b = points[j];
            if (!a.ConnectsTo(b)) continue; // Never bridge a missing relay.
            if (seen is not null && !seen.Add((a.Location, b.Location))) continue;
            lines.Add(new MapPolyline
            {
                Points = [a.Location, b.Location], Color = active ? "#2463EB" : "#8395AF",
                Thickness = active ? 3.8 : 1.5, Dashed = !active
            });
        }
    }

    // Trail geometry is immutable. Reference its first N lines instead of copying
    // the entire prefix for every frame when scrubbing a large replay.
    private sealed class TrailView(MapPolyline[] trail, int length, List<MapPolyline> active)
        : IReadOnlyList<MapPolyline>
    {
        public int Count => length + active.Count;
        public MapPolyline this[int index] => (uint)index >= (uint)Count
            ? throw new ArgumentOutOfRangeException(nameof(index))
            : index < length ? trail[index] : active[index - length];

        public IEnumerator<MapPolyline> GetEnumerator()
        {
            for (int i = 0; i < length; i++) yield return trail[i];
            foreach (var line in active) yield return line;
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private void BuildMap()
    {
        if (!HasLocations) { Lines = []; Markers = []; return; }
        var prior = Trail ? _trailCounts[_index] : 0;
        var lines = new List<MapPolyline>(Math.Max(0, Points.Count - 1));
        AddSegments(Points, lines);
        Lines = prior == 0 ? lines : new TrailView(_trailLines, prior, lines);
        var markers = new List<MapMarker>(Points.Count);
        for (int i = 0; i < Points.Count; i++)
        {
            var point = Points[i];
            if (!point.Located) continue;
            var receiver = i == Points.Count - 1;
            markers.Add(new MapMarker
            {
                Id = $"observation-{_index}-{i}", Latitude = point.Location.Lat, Longitude = point.Location.Lon,
                Label = point.Name, Tag = point.Profile, Kind = receiver ? MapMarkerKind.Self : i == 0 ? MapMarkerKind.Chat : MapMarkerKind.Hop,
                Color = receiver ? "#00856A" : i == 0 ? "#B45309" : "#2463EB",
                Badge = receiver ? "RX" : i == 0 ? "TX" : i.ToString()
            });
        }
        Markers = markers;
    }
}
