using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>A schematic of a single observed arrival. Horizontal distance is
/// sequence only. No estimated timestamps or geographic interpolation.</summary>
internal sealed class HopDiagram : Grid
{
    private readonly TextBlock _title = new() { FontSize = 12, FontWeight = FontWeight.SemiBold };
    private readonly TextBlock _received = new() { FontSize = 12, Classes = { "caption" } };
    private readonly UniformGrid _names = new() { Rows = 1 };
    private readonly Ribbon _ribbon = new();

    internal HopDiagram()
    {
        IsVisible = IsHitTestVisible = false;
        RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto");
        Margin = new Thickness(8, 6);
        foreach (var child in new Control[] { _title, _ribbon, _names, _received })
        {
            SetRow(child, Children.Count);
            Children.Add(child);
        }
        _received.Margin = new Thickness(0, 6, 0, 0);
        DetachedFromVisualTree += (_, _) => _ribbon.Stop();
    }

    internal void Clear()
    {
        _ribbon.Stop();
        IsVisible = false;
        _names.Children.Clear();
        _title.Text = _received.Text = null;
    }

    internal static string[] Labels(string origin, ReceptionRow row)
    {
        var hops = row.Hops;
        return hops.Count > 3
            ? [origin, hops[0].Name, $"+{hops.Count - 2}", hops[^1].Name, row.Receiver]
            : [origin, .. hops.Select(h => h.Name), row.Receiver];
    }

    internal void Show(string origin, ReceptionRow row, bool animate, bool multiple)
    {
        var names = Labels(origin, row);
        _title.Text = (multiple ? L.T("Latest route") : L.T("Relay order")) + " · " + row.HopCount;
        _received.Text = L.F("Received at {0}", row.Clock);
        _names.Children.Clear();
        foreach (var name in names)
        {
            var item = new TextBlock
            {
                Text = name, FontSize = 12, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(2, 0)
            };
            _names.Children.Add(item);
        }
        IsVisible = true;
        _ribbon.Show(names.Length, animate);
    }

    // Only the dots repaint during the one-shot cue.
    private sealed class Ribbon : Control
    {
        private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(40) };
        private long _start;
        private int _count;
        private readonly IBrush _colour = new SolidColorBrush(Appearance.Primary);
        private readonly Pen _line = new(new SolidColorBrush(Appearance.Primary), 1.5);
        public Ribbon()
        {
            _clock.Tick += (_, _) =>
            {
                if (!IsEffectivelyVisible || !Appearance.MotionEnabled || Environment.TickCount64 - _start >= 840 ||
                    TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized }) Stop();
                InvalidateVisual();
            };
        }
        public void Stop() => _clock.Stop();
        public void Show(int count, bool animate)
        {
            Stop();
            _count = count;
            if (animate && Appearance.MotionEnabled)
            {
                _start = Environment.TickCount64;
                _clock.Start();
            }
            InvalidateVisual();
        }
        public override void Render(DrawingContext context)
        {
            if (_count < 2) return;
            double w = Bounds.Width / _count, y = Bounds.Height / 2;
            for (int i = 0; i < _count; i++)
            {
                double x = w * (i + .5);
                if (i > 0)
                {
                    var arrow = new Point(x - 9, y);
                    context.DrawLine(_line, new Point(x - w + 8, y), arrow);
                    context.DrawLine(_line, new Point(x - 14, y - 4), arrow);
                    context.DrawLine(_line, new Point(x - 14, y + 4), arrow);
                }
                context.DrawEllipse(i == 0 || i == _count - 1 ? _colour : null, _line, new Point(x, y), 5, 5);
            }
            if (!_clock.IsEnabled) return;
            var t = Math.Clamp((Environment.TickCount64 - _start) / 840d, 0, 1);
            var p = new Point(w * (.5 + t * (_count - 1)), y);
            using (context.PushOpacity(.3)) context.DrawEllipse(_colour, null, p, 11, 11);
            context.DrawEllipse(_colour, null, p, 5, 5);
        }
    }
}
