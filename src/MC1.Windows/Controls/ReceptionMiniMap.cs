using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using Position = (double Lat, double Lon);

namespace MC1.Windows.Controls;

/// <summary>A fitted overview. The parent scrolls normally, while taps focus a receiver or open a relay.</summary>
public sealed class ReceptionMiniMap : Grid
{
    private const string LocalColor = "#00A990";
    private const string BeaconColor = "#4177DB";
    private readonly MapControl _map = new()
    {
        IsHitTestVisible = false, Focusable = false,
        IsVisible = false, ShowLabels = false
    };
    private readonly TextBlock _empty = new()
    {
        Classes = { "caption" },
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };
    private MessageReceptionViewModel? _message;
    private bool _attached;
    private bool _allowLabels;
    private readonly ReceptionTrace _trace;
    private readonly HopDiagram _diagram = new();
    private (string Packet, string Observer, DateTimeOffset At, string Route)? _shown;
    private bool _refreshQueued;

    public ReceptionMiniMap()
    {
        ClipToBounds = true;
        Background = Avalonia.Media.Brushes.Transparent;
        Tapped += OnTapped;
        Children.Add(_map);
        Children.Add(_trace = new ReceptionTrace(_map));
        Children.Add(_empty);
        Children.Add(_diagram);
        DataContextChanged += (_, _) => { if (_attached) BindMessage(DataContext as MessageReceptionViewModel); };
        SizeChanged += (_, _) => Fit();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        BindMessage(DataContext as MessageReceptionViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        BindMessage(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void BindMessage(MessageReceptionViewModel? message)
    {
        if (_message != null) _message.PropertyChanged -= OnMessageChanged;
        _message = message;
        if (_message != null) _message.PropertyChanged += OnMessageChanged;
        _refreshQueued = false;
        Refresh();
    }

    private async void OnTapped(object? sender, TappedEventArgs e)
    {
        if (_message is not { Busy: false } message) return;
        e.Handled = true;

        if (_map.Markers is MapMarker[] markers)
        {
            var click = e.GetPosition(_map);
            var closest = 18d * 18;
            MapMarker? hit = null;
            foreach (var marker in markers)
            {
                var p = _map.ToScreen(marker.Latitude, marker.Longitude);
                var dx = click.X - p.X;
                var dy = click.Y - p.Y;
                var distance = dx * dx + dy * dy;
                if (distance > closest) continue;
                hit = marker;
                closest = distance;
            }
            if (hit != null && hit.Kind != MapMarkerKind.Chat)
            {
                message.FocusLocation((hit.Latitude, hit.Longitude));
                return;
            }
        }
        await Views.ShellView.ShowReplayAsync(this, message.CreateReplay());
    }

    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Beacon positions arrive after the timeline. Fit once they have resolved, including
        // when lookup fails and only a subset of the path has known coordinates.
        if (e.PropertyName == nameof(MessageReceptionViewModel.Busy))
        {
            _refreshQueued = false;
            Refresh();
        }
        else if (_message?.Busy == false && !_refreshQueued &&
            e.PropertyName is nameof(MessageReceptionViewModel.DisplayRows) or nameof(MessageReceptionViewModel.Selected))
        {
            // Selecting a single-arrival path updates both properties. Fit only once.
            _refreshQueued = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!_refreshQueued || !_attached || sender != _message) return;
                _refreshQueued = false;
                Refresh();
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private void Refresh()
    {
        if (_message is not { Busy: false } message)
        {
            _trace.Stop();
            _diagram.Clear();
            Height = 48;
            _map.IsVisible = false;
            _map.Lines = _map.Markers = null;
            _empty.IsVisible = true;
            _empty.Text = _message == null ? "" : L.T("Loading…");
            return;
        }

        // In dense overviews, show where the packet was heard. Selecting a path
        // brings back only the corresponding links and fits their endpoints.
        bool overview = message.HasMorePaths && !message.HasFocusedPath && message.Selected == null;
        var rows = message.VisibleArrivals;
        var routes = message.VisibleRoutes();
        var shared = message.SharedRelayCounts;
        var (markers, lines) = BuildPlot(routes, rows, overview, shared);
        _allowLabels = markers.Length <= 4 && !overview;
        _map.Markers = markers;
        _map.Lines = lines;
        var latest = rows.LastOrDefault(); // visible arrivals are chronological
        var current = latest == null ? default : (message.PacketHash, latest.ObserverId ?? "", latest.At, latest.Route);
        bool changed = latest != null && _shown != current;
        _shown = current;
        _map.IsVisible = markers.Length > 0;
        _empty.IsVisible = latest == null && !_map.IsVisible;
        _empty.Text = L.T("No receptions were recorded for this message.");
        Height = _map.IsVisible ? 178 : latest == null ? 48 : 112;
        if (!_map.IsVisible && latest != null)
        {
            _trace.Stop();
            _diagram.Show(message.Origin, latest, changed, rows.Count > 1);
            return;
        }
        _diagram.Clear();
        Fit();
        // Pulse just the new or selected route. Refreshing an existing packet
        // or opening a disclosure must not restart every trail on the map.
        var pulse = changed && latest != null ? routes[rows.Count - 1] : null;
        _trace.Plot(rows, pulse == null ? [] : [pulse], shared, pulse != null);
    }

    // Duplicate arrivals stay separate on the timeline. On a small map, draw one marker per
    // location and one line per physical link, with the local path on top of Beacon paths.
    internal static (MapMarker[] Markers, MapPolyline[] Lines) BuildPlot(
        IReadOnlyList<PropagationRoute> routes, IReadOnlyList<ReceptionRow> timeline, bool overview = false,
        IReadOnlyDictionary<string, int>? shared = null)
    {
        var places = new Dictionary<Position, (MapMarkerKind Kind, string Name)>();
        var links = new Dictionary<(Position From, Position To), bool>();
        // Some offline captures have known relays but no receiver positions.
        // Keep those relays visible rather than dropping the whole plot.
        bool receiversOnly = overview && routes.Any(r => r.Points[^1].Located);
        for (int i = 0; i < routes.Count; i++)
        {
            var points = routes[i].Points;
            var local = timeline[i].Local;
            for (int j = 0; j < points.Count; j++)
            {
                var point = points[j];
                if (!point.Located) continue;
                // Keep shared relay positions in dense views without drawing a web of crossing lines.
                if (receiversOnly && j != points.Count - 1 &&
                    (point.Profile?.VerifiedKey is not { } key || shared?.ContainsKey(key) != true)) continue;
                var kind = j == points.Count - 1 ? (local ? MapMarkerKind.Self : MapMarkerKind.Repeater)
                    : j == 0 ? MapMarkerKind.Chat : MapMarkerKind.Hop;
                if (!places.TryGetValue(point.Location, out var previous) || Priority(kind) > Priority(previous.Kind))
                    places[point.Location] = (kind, point.Name);

                // Check the immediately preceding step. Never connect across a missing hop.
                if (overview || j == 0 || !points[j - 1].ConnectsTo(point)) continue;
                var a = points[j - 1].Location;
                var b = point.Location;
                if (a == b) continue;
                var edge = a.CompareTo(b) < 0 ? (a, b) : (b, a);
                if (local) links[edge] = true;
                else links.TryAdd(edge, false);
            }
        }

        var markers = places.OrderBy(pair => Priority(pair.Value.Kind)).Select((pair, i) => new MapMarker
        {
            Id = $"rx-{i}", Latitude = pair.Key.Lat, Longitude = pair.Key.Lon,
            Label = pair.Value.Name, Kind = pair.Value.Kind,
            Color = pair.Value.Kind switch
            {
                MapMarkerKind.Self => LocalColor, MapMarkerKind.Repeater => BeaconColor,
                MapMarkerKind.Chat => "#B45309", _ => "#475569"
            }
        }).ToArray();
        var lines = links.OrderBy(pair => pair.Value).Select(pair => new MapPolyline
        {
            Points = [pair.Key.From, pair.Key.To],
            Color = pair.Value ? LocalColor : BeaconColor,
            Thickness = routes.Count == 1 ? 3.5 : pair.Value ? 2.8 : 2.2
        }).ToArray();
        return (markers, lines);

        static int Priority(MapMarkerKind kind) => kind switch
        {
            MapMarkerKind.Self => 3, MapMarkerKind.Repeater => 2, MapMarkerKind.Chat => 1, _ => 0
        };
    }

    private void Fit()
    {
        if (_map.Markers is not MapMarker[] markers || markers.Length == 0 || Bounds.Width < 1 || Bounds.Height < 1) return;
        var (left, top) = markers[0].World;
        var right = left;
        var bottom = top;
        foreach (var marker in markers)
        {
            var (x, y) = marker.World;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        // MapControl draws labels below their markers. Leave room for both the
        // final label and the scale / attribution, which sit against the bottom.
        bool compact = Bounds.Height < 140;
        bool labels = _map.ShowLabels = _allowLabels && !compact && Bounds.Width >= 320;
        double topInset = compact ? 18 : 24;
        double bottomInset = compact ? 38 : labels ? 78 : 60;
        double sideInset = labels ? Math.Clamp(markers.Max(m => m.Label.Length) * 3.5 + 8, 38, 96) : 32;
        double scaleX = right == left ? double.PositiveInfinity : Math.Max(1, Bounds.Width - 2 * sideInset) / (right - left);
        double scaleY = bottom == top ? double.PositiveInfinity : Math.Max(1, Bounds.Height - topInset - bottomInset) / (bottom - top);
        _map.Zoom = Math.Clamp(Math.Log2(Math.Min(scaleX, scaleY)), 1, markers.Length == 1 ? 12 : 14);
        double shift = (bottomInset - topInset) / (2 * Math.Pow(2, _map.Zoom));
        var center = MapMath.FromPixel((left + right) / 2, (top + bottom) / 2 + shift, 0);
        _map.CenterLatitude = center.Lat;
        _map.CenterLongitude = center.Lon;
        _trace.InvalidateVisual();
    }
}
