using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MC1.Core.Maps;
using MC1.Windows.Services;

namespace MC1.Windows.Controls;

public enum MapMarkerKind { Chat, Repeater, Room, Sensor, Discovered, Self, Pin, Hop, Sample }

public sealed class MapMarker
{
    public required string Id { get; init; }
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
    public required string Label { get; init; }
    public MapMarkerKind Kind { get; init; }
    public string Color { get; init; } = "#2463EB";
    public string? Badge { get; init; }
    /// <summary>Emoji from the node's name, drawn instead of the type icon.</summary>
    public string? Emoji { get; init; }
    public object? Tag { get; init; }

    // Marker coordinates are immutable. Projection at zoom zero can be reused on every pan and zoom.
    private IBrush? _fill;
    internal IBrush Fill => _fill ??= new SolidColorBrush(Avalonia.Media.Color.Parse(Color), Kind == MapMarkerKind.Discovered ? .55 : 1);
    // Keep one layout per visible marker, including its theme and selection state.
    // Expiring a marker also drops its label, rather than retaining contact names globally.
    internal (bool Dark, bool Selected, FormattedText Text)? LabelCache { get; set; }
    private (double X, double Y)? _world;
    internal (double X, double Y) World => _world ??= MapMath.ToPixel(Latitude, Longitude, 0);
}

public sealed class MapPolyline
{
    public required IReadOnlyList<(double Lat, double Lon)> Points { get; init; }
    public string Color { get; init; } = "#2463EB";
    public double Thickness { get; init; } = 3;
    public bool Dashed { get; init; }
}

/// <summary>A lightweight slippy map: raster tiles, markers, polylines, drag/zoom.</summary>
public sealed class MapControl : Control
{
    public static readonly StyledProperty<double> CenterLatitudeProperty =
        AvaloniaProperty.Register<MapControl, double>(nameof(CenterLatitude), 39.5, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> CenterLongitudeProperty =
        AvaloniaProperty.Register<MapControl, double>(nameof(CenterLongitude), -98.35, defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> ZoomProperty =
        AvaloniaProperty.Register<MapControl, double>(nameof(Zoom), 4, defaultBindingMode: BindingMode.TwoWay);
    /// <summary>The map layer; unset follows the layer chosen on the Map page (so small maps match the main map).</summary>
    public static readonly StyledProperty<string?> LayerIdProperty =
        AvaloniaProperty.Register<MapControl, string?>(nameof(LayerId));
    public static readonly StyledProperty<IEnumerable?> MarkersProperty =
        AvaloniaProperty.Register<MapControl, IEnumerable?>(nameof(Markers));
    public static readonly StyledProperty<IEnumerable?> LinesProperty =
        AvaloniaProperty.Register<MapControl, IEnumerable?>(nameof(Lines));
    public static readonly StyledProperty<IReadOnlyList<(double, double, int)>?> HeatPointsProperty =
        AvaloniaProperty.Register<MapControl, IReadOnlyList<(double, double, int)>?>(nameof(HeatPoints));
    public static readonly StyledProperty<MapMarker?> SelectedMarkerProperty =
        AvaloniaProperty.Register<MapControl, MapMarker?>(nameof(SelectedMarker), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(IsInteractive), true);
    public static readonly StyledProperty<bool> ShowLabelsProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(ShowLabels), true);
    public static readonly StyledProperty<bool> ShowAttributionProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(ShowAttribution), true);
    public static readonly StyledProperty<bool> MetricProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(Metric), true);
    /// <summary>Shows the area an offline download saves: a frame inset by <see cref="SelectionInset"/>, the rest dimmed.</summary>
    public static readonly StyledProperty<bool> ShowSelectionProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(ShowSelection));
    public static readonly StyledProperty<Thickness> SelectionInsetProperty =
        AvaloniaProperty.Register<MapControl, Thickness>(nameof(SelectionInset), new Thickness(40));
    /// <summary>A geographic area to outline (the area of a download in progress); null for none.</summary>
    public static readonly StyledProperty<GeoBounds?> HighlightAreaProperty =
        AvaloniaProperty.Register<MapControl, GeoBounds?>(nameof(HighlightArea));

    public double CenterLatitude { get => GetValue(CenterLatitudeProperty); set => SetValue(CenterLatitudeProperty, value); }
    public double CenterLongitude { get => GetValue(CenterLongitudeProperty); set => SetValue(CenterLongitudeProperty, value); }
    public double Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public string? LayerId { get => GetValue(LayerIdProperty); set => SetValue(LayerIdProperty, value); }
    public IEnumerable? Markers { get => GetValue(MarkersProperty); set => SetValue(MarkersProperty, value); }
    public IEnumerable? Lines { get => GetValue(LinesProperty); set => SetValue(LinesProperty, value); }
    public IReadOnlyList<(double, double, int)>? HeatPoints { get => GetValue(HeatPointsProperty); set => SetValue(HeatPointsProperty, value); }
    public MapMarker? SelectedMarker { get => GetValue(SelectedMarkerProperty); set => SetValue(SelectedMarkerProperty, value); }
    public bool IsInteractive { get => GetValue(IsInteractiveProperty); set => SetValue(IsInteractiveProperty, value); }
    public bool ShowLabels { get => GetValue(ShowLabelsProperty); set => SetValue(ShowLabelsProperty, value); }
    public bool ShowAttribution { get => GetValue(ShowAttributionProperty); set => SetValue(ShowAttributionProperty, value); }
    public bool Metric { get => GetValue(MetricProperty); set => SetValue(MetricProperty, value); }
    public bool ShowSelection { get => GetValue(ShowSelectionProperty); set => SetValue(ShowSelectionProperty, value); }
    public Thickness SelectionInset { get => GetValue(SelectionInsetProperty); set => SetValue(SelectionInsetProperty, value); }
    public GeoBounds? HighlightArea { get => GetValue(HighlightAreaProperty); set => SetValue(HighlightAreaProperty, value); }

    /// <summary>Raised on right-click with the geographic position under the pointer.</summary>
    public event Action<double, double>? MapContextRequested;
    /// <summary>Raised when the pointer moves (lat, lon) for a coordinate readout.</summary>
    public event Action<double, double>? PointerLocationChanged;

    private static readonly Typeface LabelFace = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Typeface SmallFace = new(FontFamily.Default);
    private static readonly Typeface EmojiFace = new(new FontFamily("Segoe UI Emoji, Noto Color Emoji, Segoe UI Symbol"));
    private readonly Dictionary<string, Geometry?> _iconCache = new();
    private IPointer? _first, _second;
    private Point _firstPosition, _secondPosition, _pressPosition;
    private (double X, double Y) _anchor;
    private double _pinchSpan, _pinchZoom;
    private bool _dragged, _doubleTap;
    private INotifyCollectionChanged? _markersIncc, _linesIncc;
    private ActivityHeatRaster? _heat;

    static MapControl()
    {
        AffectsRender<MapControl>(CenterLatitudeProperty, CenterLongitudeProperty, ZoomProperty, LayerIdProperty, SelectedMarkerProperty, ShowLabelsProperty, MarkersProperty, LinesProperty,
            HeatPointsProperty, ShowSelectionProperty, SelectionInsetProperty, HighlightAreaProperty, IsInteractiveProperty, MetricProperty, ShowAttributionProperty);
        ClipToBoundsProperty.OverrideDefaultValue<MapControl>(true);
        FocusableProperty.OverrideDefaultValue<MapControl>(true);
    }

    public MapControl()
    {
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    // An incoming tile can improve this map only if the last render was
    // missing it or could use it as a sharper placeholder. Mini-maps share
    // the same tile service but often have unrelated viewports.
    internal sealed class MissingTiles
    {
        private readonly HashSet<TileService.TileKey> _wanted = [];

        internal void Clear() => _wanted.Clear();

        internal void Watch(TileService.TileKey tile, int? fallbackDepth)
        {
            _wanted.Add(tile);
            int limit = Math.Min(tile.Z, fallbackDepth is int depth ? depth - 1 : TileService.MaxFallbackLevels);
            for (int dz = 1; dz <= limit; dz++)
                _wanted.Add(tile with { Z = tile.Z - dz, X = tile.X >> dz, Y = tile.Y >> dz });
        }

        internal bool NeedsRedraw(List<TileService.TileKey> ready)
        {
            if (_wanted.Count == 0) return false;
            foreach (var key in ready)
            {
                if (!_wanted.Contains(key)) continue;
                Clear(); // One invalidation suffices until the next Render.
                return true;
            }
            return false;
        }
    }

    private readonly MissingTiles _missingTiles = new();
    private bool _watchingMap;
    private Visual[] _parents = [];

    // Chats and its mini map can stay mounted on another tab. Don't reserve
    // decoded tiles or keep a heat surface alive for a hidden viewport.
    private void VisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != IsVisibleProperty) return;
        if (change.GetNewValue<bool>()) InvalidateVisual();
        else ReleaseViewport();
    }

    private void ReleaseViewport()
    {
        SetTileCount(0);
        _missingTiles.Clear();
        _heat?.Dispose();
        _heat = null;
    }

    private int _visibleTileCount;
    internal int VisibleTileCount => _visibleTileCount;
    private void SetTileCount(int count)
    {
        if (_visibleTileCount == count) return;
        TileService.Instance.ResizeViewport(_visibleTileCount, count);
        _visibleTileCount = count;
    }

    private void OnTilesLoaded(List<TileService.TileKey> ready)
    {
        if (_missingTiles.NeedsRedraw(ready)) InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _watchingMap = true;
        _parents = this.GetVisualAncestors().ToArray();
        foreach (var parent in _parents) parent.PropertyChanged += VisibilityChanged;
        Rewire(ref _markersIncc, Markers);
        Rewire(ref _linesIncc, Lines);
        TileService.Instance.TilesLoaded += OnTilesLoaded;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelGesture();
        base.OnDetachedFromVisualTree(e);
        TileService.Instance.TilesLoaded -= OnTilesLoaded;
        _watchingMap = false;
        foreach (var parent in _parents) parent.PropertyChanged -= VisibilityChanged;
        _parents = [];
        // Long-lived marker and route collections must not pin a closed
        // map, its parent view and the images referenced by that tree.
        Rewire(ref _markersIncc, null);
        Rewire(ref _linesIncc, null);
        ReleaseViewport();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkersProperty) Rewire(ref _markersIncc, change.NewValue);
        else if (change.Property == LinesProperty) Rewire(ref _linesIncc, change.NewValue);
        else if (change.Property == IsVisibleProperty && _watchingMap) VisibilityChanged(this, change);
        else if (change.Property == IsInteractiveProperty && !IsInteractive) CancelGesture();
    }

    private void Rewire(ref INotifyCollectionChanged? field, object? value)
    {
        if (field is not null) field.CollectionChanged -= OnCollectionChanged;
        field = _watchingMap ? value as INotifyCollectionChanged : null;
        if (field is not null) field.CollectionChanged += OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private MapLayerInfo LayerInfo => TileService.Layer(LayerId ?? ViewModels.AppHost.Core?.Settings.Current.MapLayer);

    private double ClampZoom(double z) => Math.Clamp(z, 1, LayerInfo.MaxZoom);

    private (double X, double Y) CenterPx(double zoom) => MapMath.ToPixel(CenterLatitude, CenterLongitude, zoom);

    public Point ToScreen(double lat, double lon)
    {
        var (cx, cy) = CenterPx(Zoom);
        var (px, py) = MapMath.ToPixel(lat, lon, Zoom);
        return new Point(px - cx + Bounds.Width / 2, py - cy + Bounds.Height / 2);
    }

    public (double Lat, double Lon) FromScreen(Point p)
    {
        var (cx, cy) = CenterPx(Zoom);
        return MapMath.FromPixel(cx + p.X - Bounds.Width / 2, cy + p.Y - Bounds.Height / 2, Zoom);
    }

    /// <summary>The visible geographic bounds (north, south, west, east); west/east may run past ±180 when the view wraps.</summary>
    public (double North, double South, double West, double East) VisibleBounds()
    {
        var (n, w) = FromScreen(new Point(0, 0));
        var (s, e) = FromScreen(new Point(Bounds.Width, Bounds.Height));
        return (n, s, w, e);
    }

    /// <summary>The screen rectangle of the offline-download frame (the insets shrink on a small map).</summary>
    public Rect SelectionRect()
    {
        const double minSide = 120;
        var inset = SelectionInset;
        double Fit(double total, double a, double b, out double scaledA)
        {
            // Keep at least minSide (or what there is) between the insets.
            var room = total - minSide;
            var sum = a + b;
            var k = sum <= 0 || sum <= room ? 1 : Math.Max(0, room) / sum;
            scaledA = a * k;
            return b * k;
        }
        var right = Fit(Bounds.Width, inset.Left, inset.Right, out var left);
        var bottom = Fit(Bounds.Height, inset.Top, inset.Bottom, out var top);
        return new Rect(left, top, Math.Max(1, Bounds.Width - left - right), Math.Max(1, Bounds.Height - top - bottom));
    }

    /// <summary>The geographic area inside the offline-download frame (exactly what a download saves).</summary>
    public GeoBounds SelectionBounds()
    {
        var r = SelectionRect();
        var (n, w) = FromScreen(r.TopLeft);
        var (s, e) = FromScreen(r.BottomRight);
        return GeoBounds.FromView(n, s, w, e);
    }

    public void ZoomBy(double delta, Point? around = null)
    {
        var anchor = around ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        PlaceAt(WorldPoint(anchor), anchor, ClampZoom(Zoom + delta));
    }

    // Store the anchor in zoom-zero pixels, including blank space beyond the poles.
    // This avoids reprojecting geographic coordinates at every pointer move.
    private (double X, double Y) WorldPoint(Point position)
    {
        var (cx, cy) = CenterPx(0);
        var scale = Math.Pow(2, -Zoom);
        return (cx + (position.X - Bounds.Width / 2) * scale, cy + (position.Y - Bounds.Height / 2) * scale);
    }

    private void PlaceAt((double X, double Y) anchor, Point position, double zoom)
    {
        var scale = Math.Pow(2, zoom);
        var cx = anchor.X * scale - (position.X - Bounds.Width / 2);
        var cy = anchor.Y * scale - (position.Y - Bounds.Height / 2);
        var (lat, lon) = MapMath.FromPixel(cx, cy, zoom);
        SetCurrentValue(ZoomProperty, zoom);
        SetCurrentValue(CenterLatitudeProperty, Math.Clamp(lat, -MapMath.MaxLatitude, MapMath.MaxLatitude));
        SetCurrentValue(CenterLongitudeProperty, NormalizeLon(lon));
    }

    private static double NormalizeLon(double lon)
    {
        while (lon > 180) lon -= 360;
        while (lon < -180) lon += 360;
        return lon;
    }

    public override void Render(DrawingContext ctx)
    {
        _missingTiles.Clear();
        var w = Bounds.Width;
        var h = Bounds.Height;
        // A queued repaint can arrive after a page has been hidden. Standalone
        // offscreen maps are still allowed to render for exports.
        if (w <= 0 || h <= 0 || (_watchingMap && !IsEffectivelyVisible)) { ReleaseViewport(); return; }
        var layer = LayerInfo;
        // Overlays follow the basemap: dark labels on the dark map whatever the app's theme.
        var dark = layer.IsDark || ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        var background = layer.Background is { } lb ? Color.Parse(lb) : dark ? Color.Parse("#1C1F24") : Color.Parse("#E8EAED");
        ctx.FillRectangle(new SolidColorBrush(background), new Rect(0, 0, w, h));

        var zoom = ClampZoom(Zoom);
        var zi = (int)Math.Floor(zoom);
        var s = Math.Pow(2, zoom - zi);
        var (cx, cy) = CenterPx(zi);
        var left = cx - w / 2 / s;
        var top = cy - h / 2 / s;
        var n = 1 << zi;
        var tx0 = (int)Math.Floor(left / MapMath.TileSize);
        var ty0 = (int)Math.Floor(top / MapMath.TileSize);
        var tx1 = (int)Math.Floor((left + w / s) / MapMath.TileSize);
        var ty1 = (int)Math.Floor((top + h / s) / MapMath.TileSize);
        if (_watchingMap)
        {
            var columns = Math.Min(n, tx1 - tx0 + 1);
            var rows = Math.Max(0, Math.Min(n - 1, ty1) - Math.Max(0, ty0) + 1);
            SetTileCount(rows * columns);
        }
        var tileScreen = MapMath.TileSize * s;
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
        {
            for (var ty = Math.Max(0, ty0); ty <= Math.Min(n - 1, ty1); ty++)
            {
                for (var tx = tx0; tx <= tx1; tx++)
                {
                    var wx = ((tx % n) + n) % n;
                    var dest = new Rect((tx * MapMath.TileSize - left) * s, (ty * MapMath.TileSize - top) * s, tileScreen + 0.5, tileScreen + 0.5);
                    var key = TileService.TileKey.For(layer.Id, zi, wx, ty);
                    var bmp = TileService.Instance.GetTile(key);
                    if (bmp is not null)
                    {
                        ctx.DrawImage(bmp, new Rect(0, 0, bmp.Size.Width, bmp.Size.Height), dest);
                    }
                    else
                    {
                        var fallback = TileService.Instance.GetFallback(layer.Id, zi, wx, ty);
                        _missingTiles.Watch(key, fallback?.Dz);
                        if (fallback is not { } fb) continue;
                        var part = fb.Bitmap.Size.Width / (1 << fb.Dz);
                        ctx.DrawImage(fb.Bitmap, new Rect(fb.Ox * part, fb.Oy * part, part, part), dest);
                    }
                }
            }
        }

        if (HeatPoints is { Count: > 0 } heat) (_heat ??= new()).Draw(ctx, this, heat);
        else if (_heat != null) { _heat.Dispose(); _heat = null; }
        DrawLines(ctx);
        DrawHighlightArea(ctx);
        DrawMarkers(ctx, dark);
        if (ShowSelection) DrawSelection(ctx, w, h);
        if (ShowAttribution) DrawOverlayText(ctx, layer, w, h, dark);
    }

    private void DrawLines(DrawingContext ctx)
    {
        if (Lines is null) return;
        foreach (var obj in Lines)
        {
            if (obj is not MapPolyline line || line.Points.Count < 2) continue;
            var color = Color.Parse(line.Color);
            var pen = new Pen(new SolidColorBrush(color), line.Thickness, line.Dashed ? new DashStyle([2, 2], 0) : null, PenLineCap.Round, PenLineJoin.Round);
            var halo = new Pen(new SolidColorBrush(Colors.White, 0.8), line.Thickness + 3, null, PenLineCap.Round, PenLineJoin.Round);
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(ToScreen(line.Points[0].Lat, line.Points[0].Lon), false);
                for (var i = 1; i < line.Points.Count; i++) g.LineTo(ToScreen(line.Points[i].Lat, line.Points[i].Lon));
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, halo, geo);
            ctx.DrawGeometry(null, pen, geo);
        }
    }

    private static IBrush AccentBrush => Application.Current?.TryGetResource("App.Accent", null, out var r) == true && r is IBrush b ? b : new SolidColorBrush(Color.Parse("#2463EB"));

    private void DrawSelection(DrawingContext ctx, double w, double h)
    {
        var r = SelectionRect();
        var dim = new SolidColorBrush(Colors.Black, 0.28);
        ctx.FillRectangle(dim, new Rect(0, 0, w, r.Top));
        ctx.FillRectangle(dim, new Rect(0, r.Bottom, w, Math.Max(0, h - r.Bottom)));
        ctx.FillRectangle(dim, new Rect(0, r.Top, r.Left, r.Height));
        ctx.FillRectangle(dim, new Rect(r.Right, r.Top, Math.Max(0, w - r.Right), r.Height));
        ctx.DrawRectangle(null, new Pen(Brushes.White, 4), r, 8, 8);
        ctx.DrawRectangle(null, new Pen(AccentBrush, 2), r, 8, 8);
    }

    private void DrawHighlightArea(DrawingContext ctx)
    {
        if (HighlightArea is not { } a) return;
        var tl = ToScreen(a.North, a.West);
        var br = ToScreen(a.South, a.West + a.LongitudeSpan);
        // The copy of the area nearest the view centre.
        var worldPx = MapMath.TileSize * Math.Pow(2, Zoom);
        var shift = Math.Round((Bounds.Width / 2 - (tl.X + br.X) / 2) / worldPx) * worldPx;
        var rect = new Rect(new Point(tl.X + shift, tl.Y), new Point(br.X + shift, br.Y));
        ctx.FillRectangle(new SolidColorBrush(Color.Parse("#2463EB"), 0.10), rect);
        ctx.DrawRectangle(null, new Pen(AccentBrush, 2, new DashStyle([4, 3], 0)), rect, 4, 4);
    }

    private Geometry? Icon(string key)
    {
        if (_iconCache.TryGetValue(key, out var g)) return g;
        g = Application.Current?.TryGetResource(key, null, out var res) == true ? res as Geometry : null;
        _iconCache[key] = g;
        return g;
    }

    private static string IconFor(MapMarkerKind k) => k switch
    {
        MapMarkerKind.Repeater => "Icon.RadioTower",
        MapMarkerKind.Room => "Icon.ForumOutline",
        MapMarkerKind.Sensor => "Icon.Thermometer",
        MapMarkerKind.Self => "Icon.CrosshairsGps",
        MapMarkerKind.Pin => "Icon.MapMarker",
        MapMarkerKind.Hop or MapMarkerKind.Sample => "Icon.RouterWireless",
        _ => "Icon.Account",
    };

    private IEnumerable<(MapMarker Marker, Point P)> VisibleMarkers()
    {
        if (Markers is null) yield break;
        var scale = Math.Pow(2, Zoom);
        var (cx, cy) = CenterPx(Zoom);
        var w = Bounds.Width;
        var h = Bounds.Height;
        foreach (var obj in Markers)
        {
            if (obj is not MapMarker m) continue;
            var (x, y) = m.World;
            var p = new Point(x * scale - cx + w / 2, y * scale - cy + h / 2);
            if (p.X < -40 || p.Y < -40 || p.X > w + 40 || p.Y > h + 40) continue;
            yield return (m, p);
        }
    }

    private static readonly IPen SampleOutline = new Pen(Brushes.White, 1.2);
    private static readonly IPen StandardOutline = new Pen(Brushes.White, 2);
    private static readonly IPen SelectedOutline = new Pen(Brushes.White, 3);
    private static readonly IBrush MarkerShadow = new SolidColorBrush(Colors.Black, .25);

    private void DrawMarkers(DrawingContext ctx, bool dark)
    {
        if (Markers is null or IReadOnlyCollection<MapMarker> { Count: 0 }) return;
        var visible = VisibleMarkers().ToList();
        if (visible.Count == 0) return;
        var dense = visible.Count > 40 && visible[0].Marker.Kind == MapMarkerKind.Sample;
        var small = !IsInteractive || Bounds.Width < 320;
        var radius = small ? 9.0 : 12.0;
        var labelled = !dense && ShowLabels && !small && (visible.Count < 60 || Zoom >= 11);
        // A small occupancy grid keeps label placement linear in the number of visible markers.
        var occupied = labelled ? new HashSet<(int, int)>() : null;
        if (occupied != null)
            foreach (var (node, point) in visible)
            {
                Reserve(occupied, new Rect(point.X - 12, point.Y - 12, 24, 24));
                if (node.Badge != null) Reserve(occupied, new Rect(point.X + 6, point.Y - 18, 30, 16));
            }
        var selected = SelectedMarker;
        // Keep the selected marker on top without sorting all visible markers.
        if (selected is not null)
        {
            var index = visible.FindIndex(v => v.Marker.Id == selected.Id);
            if (index >= 0 && index != visible.Count - 1)
            {
                var last = visible[index];
                visible.RemoveAt(index);
                visible.Add(last);
            }
        }
        foreach (var (m, p) in visible)
        {
            var isSel = selected is not null && selected.Id == m.Id;
            if (dense && !isSel)
            {
                // Keep a long trip readable without drawing thousands of overlapping badges.
                ctx.DrawEllipse(m.Fill, SampleOutline, p, 4.5, 4.5);
                continue;
            }
            var r = isSel ? radius + 3 : radius;
            if (m.Kind == MapMarkerKind.Pin)
            {
                var pin = Icon("Icon.MapMarker");
                if (pin is not null)
                {
                    var size = small ? 28.0 : 36.0;
                    var b = pin.Bounds;
                    var scale = size / Math.Max(b.Width, b.Height);
                    using (ctx.PushTransform(Matrix.CreateTranslation(-b.X - b.Width / 2, -b.Y - b.Height) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(p.X, p.Y)))
                        ctx.DrawGeometry(new SolidColorBrush(Color.Parse("#E5484D")), new Pen(Brushes.White, 1.2 / scale), pin);
                }
                if (!small && !string.IsNullOrEmpty(m.Label)) DrawLabel(ctx, m, new Point(p.X, p.Y + 4), dark, true);
                continue;
            }
            ctx.DrawEllipse(MarkerShadow, null, new Point(p.X, p.Y + 1.5), r + 2, r + 2);
            if (!string.IsNullOrEmpty(m.Emoji))
            {
                // Emoji avatar: white disc with a ring in the node-type colour.
                var er = r + 2;
                ctx.DrawEllipse(Brushes.White, new Pen(new SolidColorBrush(Color.Parse(m.Color)), isSel ? 3.5 : 2.5, m.Kind == MapMarkerKind.Discovered ? new DashStyle([2, 1.5], 0) : null), p, er, er);
                var et = new FormattedText(m.Emoji, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, EmojiFace, er * 1.1, Brushes.Black);
                ctx.DrawText(et, new Point(p.X - et.Width / 2, p.Y - et.Height / 2));
            }
            else ctx.DrawEllipse(m.Fill, m.Kind == MapMarkerKind.Discovered
                ? new Pen(Brushes.White, isSel ? 3 : 2, new DashStyle([2, 1.5], 0))
                : isSel ? SelectedOutline : StandardOutline, p, r, r);
            var icon = string.IsNullOrEmpty(m.Emoji) ? Icon(IconFor(m.Kind)) : null;
            if (icon is not null)
            {
                var b = icon.Bounds;
                var size = r * 1.15;
                var scale = size / Math.Max(b.Width, b.Height);
                using (ctx.PushTransform(Matrix.CreateTranslation(-b.X - b.Width / 2, -b.Y - b.Height / 2) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(p.X, p.Y)))
                    ctx.DrawGeometry(Brushes.White, null, icon);
            }
            if (m.Badge is { Length: > 0 } badge)
            {
                var ft = new FormattedText(badge, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, 10, Brushes.White);
                var bw = Math.Max(16, ft.Width + 8);
                var br = new Rect(p.X + r - 6, p.Y - r - 6, bw, 16);
                ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#111827")), new Pen(Brushes.White, 1.5), br, 8, 8);
                ctx.DrawText(ft, new Point(br.X + (bw - ft.Width) / 2, br.Y + (16 - ft.Height) / 2));
            }
            if (labelled || isSel) DrawLabel(ctx, m, new Point(p.X, p.Y + r + 3), dark, isSel, occupied);
        }
    }

    private static bool Reserve(HashSet<(int, int)> occupied, Rect rect, bool requireFree = false)
    {
        var left = (int)Math.Floor(rect.Left / 8);
        var right = (int)Math.Floor(rect.Right / 8);
        var top = (int)Math.Floor(rect.Top / 8);
        var bottom = (int)Math.Floor(rect.Bottom / 8);
        if (requireFree)
            for (int y = top; y <= bottom; y++)
                for (int x = left; x <= right; x++)
                    if (occupied.Contains((x, y))) return false;
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++) occupied.Add((x, y));
        return true;
    }

    private static void DrawLabel(DrawingContext ctx, MapMarker marker, Point topCenter, bool dark, bool emphasize,
        HashSet<(int, int)>? occupied = null)
    {
        if (string.IsNullOrEmpty(marker.Label)) return;
        FormattedText ft;
        if (marker.LabelCache is { } entry && entry.Dark == dark && entry.Selected == emphasize)
            ft = entry.Text;
        else
        {
            ft = new FormattedText(marker.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFace, emphasize ? 12.5 : 11.5,
                new SolidColorBrush(dark ? Colors.White : Color.Parse("#111827")));
            ft.MaxTextWidth = 180;
            ft.MaxLineCount = 1;
            ft.Trimming = TextTrimming.CharacterEllipsis;
            marker.LabelCache = (dark, emphasize, ft);
        }
        var rect = new Rect(topCenter.X - ft.Width / 2 - 5, topCenter.Y, ft.Width + 10, ft.Height + 3);
        if (occupied != null && !emphasize && !Reserve(occupied, rect.Translate(new Vector(0, 5)), true))
        {
            rect = rect.Translate(new Vector(0, -rect.Height - 38));
            if (!Reserve(occupied, rect, true)) return;
        }
        ctx.DrawRectangle(new SolidColorBrush(dark ? Color.Parse("#E0202328") : Color.Parse("#E6FFFFFF")), null, rect, 5, 5);
        ctx.DrawText(ft, new Point(rect.X + 5, rect.Y + 1.5));
    }

    private void DrawOverlayText(DrawingContext ctx, MapLayerInfo layer, double w, double h, bool dark)
    {
        var fg = new SolidColorBrush(Color.Parse("#333333"));
        var ft = new FormattedText(layer.Attribution, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, SmallFace, 10, fg);
        // Narrow chat and contact maps wrap the provider credits inside their rounded corners.
        var inset = IsInteractive ? 5 : 10;
        ft.MaxTextWidth = Math.Max(1, w - 2 * inset);
        var rect = new Rect(w - ft.Width - 2 * inset, h - ft.Height - 4, ft.Width + 2 * inset, ft.Height + 4);
        ctx.DrawRectangle(new SolidColorBrush(Colors.White, 0.85), null, rect);
        ctx.DrawText(ft, new Point(rect.X + inset, rect.Y + 2));

        if (!IsInteractive) return;
        // scale bar
        var metersPerPixel = 156543.03392 * Math.Cos(CenterLatitude * Math.PI / 180) / Math.Pow(2, Zoom);
        var maxBar = 110.0;
        var maxMeters = metersPerPixel * maxBar;
        double niceUnits;
        string label;
        if (Metric)
        {
            niceUnits = Nice(maxMeters);
            label = niceUnits >= 1000 ? $"{niceUnits / 1000:0.#} km" : $"{niceUnits:0} m";
        }
        else
        {
            var feet = maxMeters * 3.28084;
            if (feet > 5280) { var miles = Nice(feet / 5280); niceUnits = miles * 1609.344; label = $"{miles:0.#} mi"; }
            else { var f = Nice(feet); niceUnits = f / 3.28084; label = $"{f:0} ft"; }
        }
        var len = niceUnits / metersPerPixel;
        var y = Math.Min(h - 26, rect.Top - 10);
        var pen = new Pen(new SolidColorBrush(Color.Parse("#333333")), 2);
        ctx.DrawRectangle(new SolidColorBrush(Colors.White, 0.7), null, new Rect(8, y - 16, len + 8, 24), 3, 3);
        ctx.DrawLine(pen, new Point(12, y), new Point(12 + len, y));
        ctx.DrawLine(pen, new Point(12, y - 5), new Point(12, y + 1));
        ctx.DrawLine(pen, new Point(12 + len, y - 5), new Point(12 + len, y + 1));
        var lt = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, SmallFace, 10, fg);
        ctx.DrawText(lt, new Point(14, y - 15));
    }

    private static double Nice(double v)
    {
        if (v <= 0) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        var d = v / p;
        return (d >= 5 ? 5 : d >= 2 ? 2 : 1) * p;
    }

    // ---- interaction ----

    private MapMarker? HitTestMarker(Point p)
    {
        MapMarker? best = null;
        var bestDistanceSquared = 18.0 * 18.0;
        foreach (var (m, sp) in VisibleMarkers())
        {
            var dx = sp.X - p.X;
            var dy = sp.Y - p.Y;
            var distanceSquared = dx * dx + dy * dy;
            if (distanceSquared < bestDistanceSquared) { bestDistanceSquared = distanceSquared; best = m; }
        }
        return best;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive) return;
        var point = e.GetCurrentPoint(this);
        var touch = e.Pointer.Type == PointerType.Touch;
        if (touch) e.PreventGestureRecognition();
        if (_first is not null)
        {
            // Only a second distinct touch can turn a drag into a pinch.
            e.Handled = true;
            if (!touch || _first.Type != PointerType.Touch || e.Pointer == _first || _second is not null) return;
            _second = e.Pointer;
            _secondPosition = point.Position;
            _dragged = true;
            _anchor = WorldPoint(Midpoint);
            _pinchZoom = Zoom;
            _pinchSpan = FingerSpan;
            e.Pointer.Capture(this);
            return;
        }
        if (point.Properties.IsRightButtonPressed)
        {
            var (lat, lon) = FromScreen(point.Position);
            MapContextRequested?.Invoke(lat, lon);
            return;
        }
        if (!touch && !point.Properties.IsLeftButtonPressed) return;
        Focus();
        if (!touch && e.ClickCount == 2)
        {
            ZoomBy(1, point.Position);
            e.Handled = true;
            return;
        }
        _first = e.Pointer;
        _firstPosition = _pressPosition = point.Position;
        _anchor = WorldPoint(point.Position);
        _dragged = false;
        // A second finger may still arrive. Wait for release before zooming on a double tap.
        _doubleTap = touch && e.ClickCount == 2;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private Point Midpoint => new((_firstPosition.X + _secondPosition.X) / 2, (_firstPosition.Y + _secondPosition.Y) / 2);
    private double FingerSpan => Math.Max(8, Point.Distance(_firstPosition, _secondPosition));

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (IsInteractive && PointerLocationChanged is not null)
        {
            var (lat, lon) = FromScreen(pos);
            PointerLocationChanged(lat, lon);
        }
        if (e.Pointer == _first) _firstPosition = pos;
        else if (e.Pointer == _second) _secondPosition = pos;
        else return;
        e.Handled = true;
        if (_second is not null)
        {
            // Work from the initial span, avoiding accumulated error and drift at zoom limits.
            PlaceAt(_anchor, Midpoint, ClampZoom(_pinchZoom + Math.Log2(FingerSpan / _pinchSpan)));
            return;
        }
        if (!_dragged)
        {
            if (Math.Abs(pos.X - _pressPosition.X) + Math.Abs(pos.Y - _pressPosition.Y) < 4) return;
            _dragged = true;
            if (e.Pointer.Type != PointerType.Touch) Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        PlaceAt(_anchor, pos, Zoom);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer != _first && e.Pointer != _second) return;
        var tap = !_dragged;
        var pos = e.GetPosition(this);
        EndPointer(e.Pointer);
        if (e.Pointer.Captured == this) e.Pointer.Capture(null);
        e.Handled = true;
        if (!tap) return;
        if (_doubleTap) ZoomBy(1, pos);
        else SetCurrentValue(SelectedMarkerProperty, HitTestMarker(pos));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _first || e.Pointer == _second) EndPointer(e.Pointer);
    }

    private void EndPointer(IPointer pointer)
    {
        if (_second is null)
        {
            _first = null;
            if (_dragged && pointer.Type != PointerType.Touch) Cursor = new Cursor(StandardCursorType.Hand);
            return;
        }
        // Continue panning from the surviving finger. Neither release is a tap.
        if (pointer == _first)
        {
            _first = _second;
            _firstPosition = _secondPosition;
        }
        _second = null;
        _anchor = WorldPoint(_firstPosition);
    }

    private void CancelGesture()
    {
        var first = _first;
        var second = _second;
        _first = _second = null;
        if (first is not null && _dragged && first.Type != PointerType.Touch) Cursor = new Cursor(StandardCursorType.Hand);
        if (first?.Captured == this) first.Capture(null);
        if (second?.Captured == this) second.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!IsInteractive) return;
        ZoomBy(e.Delta.Y * 0.5, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsInteractive) return;
        const double step = 80;
        var (cx, cy) = CenterPx(Zoom);
        (double X, double Y)? target = e.Key switch
        {
            Key.Left => (cx - step, cy),
            Key.Right => (cx + step, cy),
            Key.Up => (cx, cy - step),
            Key.Down => (cx, cy + step),
            _ => null,
        };
        if (target is { } t)
        {
            var (lat, lon) = MapMath.FromPixel(t.X, t.Y, Zoom);
            CenterLatitude = Math.Clamp(lat, -MapMath.MaxLatitude, MapMath.MaxLatitude);
            CenterLongitude = NormalizeLon(lon);
            e.Handled = true;
        }
        else if (e.Key is Key.OemPlus or Key.Add) { ZoomBy(1); e.Handled = true; }
        else if (e.Key is Key.OemMinus or Key.Subtract) { ZoomBy(-1); e.Handled = true; }
    }
}
