using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using MC1.Core.Services;

namespace MC1.Windows.Controls;

/// <summary>Sum compact radial kernels on a reduced grid. Nearby stations add to one hotspot.</summary>
public sealed class ActivityHeatLayer : Control
{
    private readonly ActivityHeatRaster _raster = new();
    private MapControl? _map;
    private IReadOnlyList<(double Lat, double Lon, int Weight)> _points = [];
    private IReadOnlyList<ActivityLink> _links = [];
    private ActivityLink? _selected;

    public void SetLinks(IReadOnlyList<ActivityLink> links, ActivityLink? selected = null)
    {
        _links = links;
        _selected = selected;
        InvalidateVisual();
    }

    private void DrawLinks(DrawingContext context)
    {
        if (_map == null || _links.Count == 0) return;
        var pen = new Pen(new SolidColorBrush(Color.Parse(_selected == null ? "#B1226299" : "#54226299")), 2);
        foreach (var link in _links) Arrow(link, pen);
        if (_selected != null) Arrow(_selected, new Pen(Brushes.DarkOrange, 4));

        void Arrow(ActivityLink link, Pen stroke)
        {
            var from = _map.ToScreen(link.From.Lat, link.From.Lon);
            var to = _map.ToScreen(link.To.Lat, link.To.Lon);
            context.DrawLine(stroke, from, to);
            var dx = to.X - from.X;
            var dy = to.Y - from.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if (length < 14) return;
            var tip = new Point(from.X + dx * .68, from.Y + dy * .68);
            var x = dx / length;
            var y = dy / length;
            context.DrawLine(stroke, tip, new Point(tip.X - 8*x + 5*y, tip.Y - 8*y - 5*x));
            context.DrawLine(stroke, tip, new Point(tip.X - 8*x - 5*y, tip.Y - 8*y + 5*x));
        }
    }

    public void SetPoints(MapControl map, IReadOnlyList<(double Lat, double Lon, int Weight)> points)
    {
        if (_map != map)
        {
            if (_map != null) _map.PropertyChanged -= Move;
            _map = map;
            map.PropertyChanged += Move;
        }
        _points = points;
        InvalidateVisual();
    }

    private void Move(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == MapControl.CenterLatitudeProperty || e.Property == MapControl.CenterLongitudeProperty ||
            e.Property == MapControl.ZoomProperty || e.Property == BoundsProperty) InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_map == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (_points.Count > 0) _raster.Draw(context, _map, _points);
        DrawLinks(context);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _raster.Dispose();
        base.OnDetachedFromVisualTree(e);
    }
}

/// <summary>Shared by history and the workspace. Cache the density image across tile loads.</summary>
internal sealed class ActivityHeatRaster : IDisposable
{
    private const int Step = 4, Radius = 10;
    private WriteableBitmap? _image;
    private float[] _density = [];
    private int[] _pixels = [];
    private IReadOnlyList<(double Lat, double Lon, int Weight)>? _points;
    private (double, double, double, Size) _viewport;

    public void Draw(DrawingContext context, MapControl map, IReadOnlyList<(double Lat, double Lon, int Weight)> points)
    {
        var w = (int)Math.Ceiling(map.Bounds.Width / Step);
        var h = (int)Math.Ceiling(map.Bounds.Height / Step);
        var viewport = (map.CenterLatitude, map.CenterLongitude, map.Zoom, map.Bounds.Size);
        if (_image == null || _points != points || _viewport != viewport)
        {
            _viewport = viewport;
            _points = points;
            Render(map, w, h);
        }
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
            context.DrawImage(_image!, new Rect(0, 0, w, h), new Rect(0, 0, w * Step, h * Step));
    }

    private void Render(MapControl map, int w, int h)
    {
        if (_image == null || _image.PixelSize != new PixelSize(w, h))
        {
            _image?.Dispose();
            _image = new WriteableBitmap(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
            _density = new float[w * h];
            _pixels = new int[w * h];
        }
        else Array.Clear(_density);

        var scale = Math.Log(1 + _points!.Max(p => Math.Max(p.Weight, 1)));
        foreach (var (lat, lon, weight) in _points!)
        {
            var p = map.ToScreen(lat, lon);
            var x = p.X / Step - 0.5;
            var y = p.Y / Step - 0.5;
            for (int j = Math.Max(0, (int)y - Radius); j <= Math.Min(h - 1, (int)y + Radius); j++)
                for (int i = Math.Max(0, (int)x - Radius); i <= Math.Min(w - 1, (int)x + Radius); i++)
                {
                    var k = 1 - ((i - x) * (i - x) + (j - y) * (j - y)) / (Radius * Radius);
                    if (k > 0) _density[j * w + i] += (float)(weight * k * k * k * k);
                }
        }

        for (int i = 0; i < _density.Length; i++)
            _pixels[i] = _density[i] <= 0 ? 0 :
                Palette[Math.Min(255, (int)(255 * Math.Log(1 + _density[i]) / scale))];
        using (var buffer = _image.Lock())
            for (int j = 0; j < h; j++)
                Marshal.Copy(_pixels, j * w, buffer.Address + j * buffer.RowBytes, w);
    }

    private static readonly int[] Palette = Enumerable.Range(0, 256).Select(i =>
    {
        var alpha = Math.Min(195, i * 6);
        var red = Math.Clamp((i - 55) * 3, 0, 255);
        var green = Math.Clamp(170 + Math.Min(i, 260 - i * 2), 55, 230);
        var blue = Math.Clamp(320 - i * 2, 30, 255);
        return (alpha << 24) | (red << 16) | (green << 8) | blue;
    }).ToArray();

    public void Dispose()
    {
        _image?.Dispose();
        _image = null;
        _points = null;
        _density = [];
        _pixels = [];
    }
}
