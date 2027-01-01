using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Windows.ViewModels;
using Position = (double Lat, double Lon);

namespace MC1.Windows.Controls;

// Draw on a separate layer so a short selection cue doesn't repaint map tiles.
// Travel is illustrative. Only the receiver timestamps are measurements.
internal sealed class ReceptionTrace : Control
{
    private readonly MapControl _map;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private static readonly Pen Ring = new(Brush.Parse("#F6B641"), 2.5);
    private static readonly Pen Outline = new(Brush.Parse("#713B1B"), 1);
    private static readonly IBrush PointColour = Brush.Parse("#FFC656");
    private Position[] _shared = [];
    private (Position Start, Position End)[][] _legs = [];
    private long _started;
    private double _duration;

    public ReceptionTrace(MapControl map)
    {
        _map = map;
        IsHitTestVisible = false;
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible || !Services.Appearance.MotionEnabled ||
                TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized } ||
                Environment.TickCount64 - _started >= _duration)
            {
                _timer.Stop();
                _legs = [];
            }
            InvalidateVisual();
        };
    }

    public void Stop()
    {
        _timer.Stop();
        _shared = [];
        _legs = [];
        InvalidateVisual();
    }

    internal static (Position Start, Position End)[] ConnectedLegs(PropagationRoute route)
    {
        var points = route.Points;
        var legs = new List<(Position, Position)>();
        for (var i = 1; i < points.Count; i++)
            if (points[i - 1].ConnectsTo(points[i]) && points[i - 1].Location != points[i].Location)
                legs.Add((points[i - 1].Location, points[i].Location));
        return legs.ToArray();
    }

    public void Plot(IReadOnlyList<ReceptionRow> rows, IReadOnlyList<PropagationRoute> routes,
        IReadOnlyDictionary<string, int> shared, bool focused)
    {
        Stop();
        if (shared.Count != 0)
            _shared = rows.SelectMany(r => r.Hops)
                .Where(h => h.VerifiedKey is { } key && shared.ContainsKey(key) && h.Point.Located)
                .Select(h => h.Point.Location).Distinct().ToArray();
        if (!focused || !Services.Appearance.MotionEnabled) return;
        // A path can fan out to many receivers. Bound per-frame drawing work.
        _legs = routes.Select(ConnectedLegs).Where(p => p.Length > 0).Take(12).ToArray();
        if (_legs.Length == 0) return;
        _duration = Math.Clamp(_legs.Max(p => p.Length) * 380, 850, 2400);
        _started = Environment.TickCount64;
        _timer.Start();
    }

    public override void Render(DrawingContext context)
    {
        foreach (var point in _shared)
            context.DrawEllipse(null, Ring, _map.ToScreen(point.Lat, point.Lon), 14, 14);
        if (_legs.Length == 0) return;
        double elapsed = (Environment.TickCount64 - _started) / _duration;
        if (elapsed < 0 || elapsed >= 1) return;
        foreach (var legs in _legs)
        {
            var progress = elapsed * legs.Length;
            var (a, b) = legs[(int)progress];
            var start = _map.ToScreen(a.Lat, a.Lon);
            var end = _map.ToScreen(b.Lat, b.Lon);
            var t = progress % 1;
            var p = new Point(start.X + (end.X - start.X) * t, start.Y + (end.Y - start.Y) * t);
            context.DrawEllipse(PointColour, Outline, p, 5, 5);
            context.DrawEllipse(Brushes.White, null, p, 2, 2);
        }
    }
}
