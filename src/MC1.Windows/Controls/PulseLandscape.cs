using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>Static scenery for the Network pulse card. No decorative nodes or made-up routes.</summary>
public sealed class PulseLandscape : Control
{
    private static readonly Geometry Sky = Geometry.Parse(
        "M0 0 H480 V8 C404 54 350 5 293 26 S203 21 170 38 L0 54 Z");
    private static readonly Geometry Light = Geometry.Parse(
        "M134 0 H480 V6 C428 38 386 8 310 17 S228 43 185 44 L134 55 Z");
    private static readonly Geometry Mountains = Geometry.Parse(
        "M0 61 L113 52 158 42 207 46 241 36 259 38 292 27 319 34 326 32 349 42 " +
        "387 40 405 33 422 35 453 27 480 33 V64 H0 Z");
    private static readonly Geometry Forest = Geometry.Parse(
        "M0 59 L172 54 205 48 229 52 270 44 297 37 318 43 338 42 359 47 392 44 434 39 480 47 V64 H0 Z");
    private static readonly Geometry Pines = BuildPines();
    private static readonly Geometry Tower = Geometry.Parse("M-7 24 L0 0 7 24 M-5 17 H5 M-5 17 L5 24 M5 17 L-5 24");
    private static readonly Geometry Signal = Geometry.Parse(
        "M-5 -5 A7 7 0 0 0 -5 5 M5 -5 A7 7 0 0 1 5 5 M-8 -8 A11 11 0 0 0 -8 8 M8 -8 A11 11 0 0 1 8 8");

    private static Geometry BuildPines()
    {
        var trees = new StreamGeometry();
        using var path = trees.Open();
        for (int x = 142; x < 486; x += 4)
        {
            var y = 54 + Math.Sin(x * .062) * 4 + Math.Cos(x * .041) * 3;
            var h = 3 + (x * 17 % 9);
            path.BeginFigure(new Point(x, y - h), true);
            path.LineTo(new Point(x + 2.3, y + 1));
            path.LineTo(new Point(x + 1, y + 1));
            path.LineTo(new Point(x + 3.5, 64));
            path.LineTo(new Point(x - 3.5, 64));
            path.LineTo(new Point(x - 1, y + 1));
            path.LineTo(new Point(x - 2.3, y + 1));
            path.EndFigure(true);
        }
        return trees;
    }

    internal static Point Position(Size size) => new(size.Width * .79, size.Height * .37);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Appearance.Changed += InvalidateVisual;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Appearance.Changed -= InvalidateVisual;
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var primary = Appearance.Primary;
        var secondary = Appearance.Secondary;
        var ground = new SolidColorBrush(Appearance.Background);
        var beam = new SolidColorBrush(primary);
        var halo = new SolidColorBrush(secondary);
        var shade = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Appearance.Background, .19),
                new GradientStop(Fade(Appearance.Background, 0), .65) }
        };
        using (context.PushTransform(Matrix.CreateScale(size.Width / 480, size.Height / 64)))
        {
            context.FillRectangle(ground, new Rect(0, 0, 480, 64));
            if (!Appearance.IsOled)
            {
                context.DrawGeometry(Aurora(primary, 134), null, Sky);
                context.DrawGeometry(Aurora(secondary, 88), null, Light);
                using (context.PushOpacity(.12)) context.FillRectangle(beam, new Rect(0, 0, 480, 64));
                using (context.PushOpacity(.48)) context.DrawGeometry(ground, null, Mountains);
                using (context.PushOpacity(.72)) context.DrawGeometry(ground, null, Forest);
                context.DrawGeometry(ground, null, Pines);
                context.FillRectangle(shade, new Rect(0, 0, 480, 64));
            }
        }
        var pos = Position(size);
        using var tower = context.PushTransform(Matrix.CreateTranslation(pos.X, pos.Y));
        var ink = new Pen(beam, 1.6, lineCap: PenLineCap.Round);
        context.DrawEllipse(ground, null, default, 15, 15);
        context.DrawGeometry(null, ink, Tower);
        context.DrawGeometry(null, ink, Signal);
        context.DrawEllipse(halo, null, default, 2.9, 2.9);

        static Color Fade(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
        static LinearGradientBrush Aurora(Color c, byte alpha) => new()
        {
            StartPoint = new RelativePoint(.4, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(.54, .92, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Fade(c, 0), 0), new GradientStop(Fade(c, alpha), 1) }
        };
    }
}

/// <summary>Only the two rings repaint. Home's existing RX event limits arrivals to one cue per 1.5 s.</summary>
public sealed class RadioFlare : Control
{
    public static readonly StyledProperty<bool> ReceivingProperty =
        AvaloniaProperty.Register<RadioFlare, bool>(nameof(Receiving));
    public bool Receiving { get => GetValue(ReceivingProperty); set => SetValue(ReceivingProperty, value); }

    private const int Duration = 680;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private long _start;
    private Pen? _wave;
    private bool _outside;

    public RadioFlare()
    {
        EffectiveViewportChanged += (_, e) =>
        {
            _outside = !e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            if (_outside) Stop();
        };
        _clock.Tick += (_, _) =>
        {
            if (Environment.TickCount64 - _start >= Duration || !CanRun()) Stop();
            else InvalidateVisual();
        };
    }

    private bool CanRun() => !_outside && IsEffectivelyVisible && Bounds.Width > 0 &&
        TopLevel.GetTopLevel(this) is { IsVisible: true } &&
        AppHost.Core?.Messages is { AppIsForeground: true, ScreenLocked: false } && Appearance.MotionEnabled;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != ReceivingProperty || !Receiving || !CanRun()) return;
        _start = Environment.TickCount64;
        _wave = new Pen(new SolidColorBrush(Appearance.Secondary), 1.6);
        _clock.Start();
        InvalidateVisual();
    }

    private void Stop()
    {
        if (_wave == null) return;
        _clock.Stop();
        _wave = null;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        if (_wave == null) return;
        var centre = PulseLandscape.Position(Bounds.Size);
        for (int i = 0; i < 2; i++)
        {
            var p = (Environment.TickCount64 - _start - i * 150) / (Duration - 150d);
            if (p is < 0 or > 1) continue;
            using var fade = context.PushOpacity((1 - p) * .9);
            var radius = 13 + p * 29;
            context.DrawEllipse(null, _wave, centre, radius, radius);
        }
    }
}
