using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

// Only this layer changes while a hop is in flight. Neither the map nor the
// labels are re-created on every animation frame.
public sealed class CartoReplayTrail : Control
{
    internal MapControl? Map { get; set; }

    public override void Render(DrawingContext context)
    {
        if (Map == null || DataContext is not PropagationViewModel { ShowMap: true } vm ||
            vm.Points.Count == 0 || vm.Progress >= 1) return;
        var position = vm.Progress * (vm.Points.Count - 1);
        int index = (int)position;
        var a = vm.Points[index];
        var b = vm.Points[Math.Min(index + 1, vm.Points.Count - 1)];
        var t = position - index;
        if (!a.ConnectsTo(b))
        {
            // An unconfirmed hop is a gap. Pulse at the known end only.
            if (t < .25 && a.Located) b = a;
            else if (t > .75 && b.Located) a = b;
            else return;
        }
        using var clip = context.PushClip(new Rect(0, 0, Bounds.Width,
            Math.Max(0, Bounds.Height - (Bounds.Width < 340 ? 29 : 16))));
        CartoSurface.DrawTrail(context, Map.ToScreen(a.Location.Lat, a.Location.Lon),
            Map.ToScreen(b.Location.Lat, b.Location.Lon), t * 1.5);
    }
}
