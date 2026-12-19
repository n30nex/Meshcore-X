using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

/// <summary>Draw only the numeric comparison schema. No map, screen capture, receiver labels or packet metadata.</summary>
public static class PathDiagramRenderer
{
    private const int Columns = 16;
    private static int Rows(int[] hops) => Math.Max(1, (hops.Length + Columns - 1) / Columns);

    public static RenderTargetBitmap Draw(PathDiagram diagram)
    {
        int height = 324 + (Rows(diagram.A) + Rows(diagram.B)) * 104;
        var bitmap = new RenderTargetBitmap(new PixelSize(1280, height), new Vector(96, 96));
        try
        {
            using var ctx = bitmap.CreateDrawingContext();
            var bg = Brush.Parse("#0B1526");
            var muted = Brush.Parse("#ADBED9");
            var mint = Brush.Parse("#5DE5AE");
            var blue = Brush.Parse("#69BCFF");
            var orange = Brush.Parse("#FFB65E");
            ctx.FillRectangle(bg, new Rect(0, 0, 1280, height));
            ctx.FillRectangle(mint, new Rect(0, 0, 1280, 6));
            Text("MeshCore-XCAN     /     PATH COMPARISON", 48, 36, 23, mint);
            Text("Two arrivals, one packet", 46, 74, 42, Brushes.White);
            Text($"{diagram.Shared} shared relay{(diagram.Shared == 1 ? "" : "s")}", 908, 48, 28, mint);
            if (diagram.RoundedDeltaMs is { } delay)
                Text(delay == 0 ? "Within 0.1 s" : $"{(delay > 0 ? "A" : "B")} first by ≈ {Math.Abs(delay / 1000d):0.0} s",
                    908, 89, 22, muted);
            int y = 154;
            DrawPath("A", diagram.A, blue);
            DrawPath("B", diagram.B, orange);
            Text("S1, S2…   Shared relay", 48, y + 10, 21, mint);
            Text("•   Other relay", 428, y + 10, 21, Brushes.White);
            Text("?   Unverified identity", 726, y + 10, 21, muted);
            Text("Relays in reception order     /     Anonymous schematic     /     No geographic scale", 48, y + 55, 20, muted);
            return bitmap;

            void Text(string value, double x, double top, double size, IBrush colour, bool centered = false)
            {
                var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, colour);
                ctx.DrawText(text, new Point(centered ? x - text.Width / 2 : x, centered ? top - text.Height / 2 : top));
            }

            void DrawPath(string label, int[] hops, IBrush colour)
            {
                ctx.DrawRectangle(Brush.Parse("#14243B"), null, new Rect(40, y, 1200, 104 * Rows(hops)), 18, 18);
                Text(label, 90, y + 52, 42, colour, true);
                Text(hops.Length switch { 0 => "Direct", 1 => "1 hop", _ => $"{hops.Length} hops" }, 134, y + 38, 21, muted);
                for (int row = 0; row < Rows(hops); row++, y += 104)
                {
                    int count = Math.Min(Columns, hops.Length - row * Columns);
                    double center = y + 52;
                    Text(row == 0 ? "TX" : "…", 308, center, 20, muted, true);
                    Text(row == Rows(hops) - 1 ? "RX" : "…", 1194, center, 20, muted, true);
                    var pen = new Pen(colour, 3);
                    ctx.DrawLine(pen, new Point(341, center), new Point(1158, center));
                    ctx.DrawLine(pen, new Point(1148, center - 9), new Point(1158, center));
                    ctx.DrawLine(pen, new Point(1148, center + 9), new Point(1158, center));
                    for (int i = 0; i < count; i++)
                    {
                        int alias = hops[row * Columns + i];
                        double x = 333 + 828d * (i + 1) / (count + 1);
                        var fill = alias > 0 ? mint : alias == 0 ? colour : muted;
                        ctx.DrawEllipse(fill, null, new Point(x, center), 21, 21);
                        Text(alias switch { -1 => "?", 0 => "•", _ => $"S{alias}" }, x, center,
                            alias is <= 0 ? 24 : alias > 99 ? 13 : 17, bg, true);
                    }
                }
                y += 20;
            }
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
