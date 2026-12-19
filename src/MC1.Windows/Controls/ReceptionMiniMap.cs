using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using Position = (double Lat, double Lon);

namespace MC1.Windows.Controls;

/// <summary>A fitted, read-only overview of all recorded paths for the selected message.</summary>
public sealed class ReceptionMiniMap : Grid
{
    private const string LocalColor = "#00856A";
    private const string BeaconColor = "#2463EB";
    private readonly MapControl _map = new()
    {
        IsInteractive = false, IsHitTestVisible = false, Focusable = false,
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

    public ReceptionMiniMap()
    {
        ClipToBounds = true;
        Children.Add(_map);
        Children.Add(_empty);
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
        Refresh();
    }

    private void OnMessageChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Beacon positions arrive after the timeline. Fit once they have resolved, including
        // when lookup fails and only a subset of the path has known coordinates.
        if (e.PropertyName == nameof(MessageReceptionViewModel.Busy) ||
            (e.PropertyName == nameof(MessageReceptionViewModel.Timeline) && _message?.Busy == false))
            Refresh();
    }

    private void Refresh()
    {
        if (_message is not { Busy: false } message)
        {
            Height = 48;
            _map.IsVisible = false;
            _map.Lines = _map.Markers = null;
            _empty.IsVisible = true;
            _empty.Text = _message == null ? "" : L.T("Loading…");
            return;
        }

        var (markers, lines) = BuildPlot(message.BuildRoutes(), message.Timeline);
        _map.Markers = markers;
        _map.Lines = lines;
        _map.IsVisible = markers.Length > 0;
        _empty.IsVisible = !_map.IsVisible;
        Height = markers.Length == 0 ? 48 : 170;
        _empty.Text = L.T("No known locations");
        Fit();
    }

    // Duplicate arrivals stay separate on the timeline. On a small map, draw one marker per
    // location and one line per physical link, with the local path on top of Beacon paths.
    internal static (MapMarker[] Markers, MapPolyline[] Lines) BuildPlot(
        IReadOnlyList<PropagationRoute> routes, IReadOnlyList<ReceptionRow> timeline)
    {
        var places = new Dictionary<Position, (MapMarkerKind Kind, string Name)>();
        var links = new Dictionary<(Position From, Position To), bool>();
        for (int i = 0; i < routes.Count; i++)
        {
            var points = routes[i].Points;
            var local = timeline[i].Local;
            for (int j = 0; j < points.Count; j++)
            {
                var point = points[j];
                if (!point.Located) continue;
                var kind = j == points.Count - 1 ? (local ? MapMarkerKind.Self : MapMarkerKind.Repeater)
                    : j == 0 ? MapMarkerKind.Chat : MapMarkerKind.Hop;
                if (!places.TryGetValue(point.Location, out var previous) || Priority(kind) > Priority(previous.Kind))
                    places[point.Location] = (kind, point.Name);

                // Check the immediately preceding step. Never connect across a missing hop.
                if (j == 0 || !points[j - 1].ConnectsTo(point)) continue;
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
            Thickness = pair.Value ? 2.8 : 1.8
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
        var center = MapMath.FromPixel((left + right) / 2, (top + bottom) / 2, 0);
        _map.CenterLatitude = center.Lat;
        _map.CenterLongitude = center.Lon;
        // Projected bounds include the icon radius and the basemap attribution strip.
        double scaleX = right == left ? double.PositiveInfinity : Math.Max(1, Bounds.Width - 44) / (right - left);
        double scaleY = bottom == top ? double.PositiveInfinity : Math.Max(1, Bounds.Height - 64) / (bottom - top);
        _map.Zoom = Math.Clamp(Math.Log2(Math.Min(scaleX, scaleY)), 1, markers.Length == 1 ? 12 : 14);
    }
}
