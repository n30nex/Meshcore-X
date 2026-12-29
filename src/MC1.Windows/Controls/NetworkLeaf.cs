using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MC1.Windows.Services;

namespace MC1.Windows.Controls;

/// <summary>The header and launch page share one scalable mark, including the packet paths.</summary>
public sealed class NetworkLeaf : Control
{
    private static readonly Geometry Leaf = Geometry.Parse(
        "M47 94 L48 73 22 77 26 67 5 49 13 45 9 29 25 33 30 26 38 39 33 14 42 19 " +
        "50 3 58 19 67 14 62 39 70 26 75 33 91 29 87 45 95 49 74 67 78 77 52 73 53 94 Z");
    private static readonly Point Hub = new(50, 53);
    private static readonly Point[] Tips = [new(29, 45), new(50, 28), new(71, 45)];
    private Paint? _paint;

    internal sealed class Paint
    {
        internal readonly IBrush Fill = new SolidColorBrush(Appearance.Primary);
        internal readonly IBrush Ink = new SolidColorBrush(Appearance.OnPrimary);
        internal readonly IPen Branch;

        internal Paint() => Branch = new Pen(Ink, 3.7, lineCap: PenLineCap.Round);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Appearance.Changed += InvalidatePaint;
        InvalidatePaint();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Appearance.Changed -= InvalidatePaint;
        base.OnDetachedFromVisualTree(e);
    }

    private void InvalidatePaint()
    {
        _paint = null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context) =>
        Draw(context, _paint ??= new Paint(), new Point(Bounds.Width / 2, Bounds.Height / 2),
            Math.Min(Bounds.Width, Bounds.Height), 1);

    internal static void Draw(DrawingContext context, Paint paint, Point centre, double size, double progress)
    {
        if (size <= 0) return;
        var scale = size / 100;
        using var placement = context.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation(centre.X - size / 2, centre.Y - size / 2));
        context.DrawGeometry(paint.Fill, null, Leaf);
        if (progress <= 0) return;

        var stem = Math.Min(progress * 3, 1);
        context.DrawLine(paint.Branch, new Point(50, 76), new Point(50, 76 - 23 * stem));
        if (stem < 1) return;
        context.DrawEllipse(paint.Ink, null, Hub, 5, 5);
        var distance = (progress * 3 - 1) / 2;
        foreach (var tip in Tips)
        {
            var end = new Point(Hub.X + (tip.X - Hub.X) * distance, Hub.Y + (tip.Y - Hub.Y) * distance);
            context.DrawLine(paint.Branch, Hub, end);
            var radius = 4.5 * Math.Min(1, 3 * distance);
            context.DrawEllipse(paint.Ink, null, end, radius, radius);
        }
    }
}
