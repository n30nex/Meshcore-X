using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace MC1.Windows.Controls;

public sealed record SignalObservation(DateTimeOffset Time, double Value, string Label);

/// <summary>Each point is a local RX sample. Gaps and duplicate timestamps keep their true spacing.</summary>
public sealed class SignalPlot : Control
{
    public static readonly StyledProperty<IReadOnlyList<SignalObservation>> SamplesProperty =
        AvaloniaProperty.Register<SignalPlot, IReadOnlyList<SignalObservation>>(nameof(Samples), Array.Empty<SignalObservation>());
    public static readonly StyledProperty<int> SelectedProperty =
        AvaloniaProperty.Register<SignalPlot, int>(nameof(Selected), -1);
    public IReadOnlyList<SignalObservation> Samples { get => GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public int Selected { get => GetValue(SelectedProperty); set => SetValue(SelectedProperty, value); }
    static SignalPlot()
    {
        AffectsRender<SignalPlot>(SamplesProperty, SelectedProperty);
        FocusableProperty.OverrideDefaultValue<SignalPlot>(true);
        ClipToBoundsProperty.OverrideDefaultValue<SignalPlot>(true);
    }

    private double X(int i)
    {
        double span = (Samples[^1].Time - Samples[0].Time).TotalMilliseconds;
        return span <= 0 ? Bounds.Width / 2 : 46 + (Bounds.Width - 56) *
            ((Samples[i].Time - Samples[0].Time).TotalMilliseconds / span);
    }

    private void Pick(double x)
    {
        if (Samples.Count > 0)
            SetCurrentValue(SelectedProperty, Enumerable.Range(0, Samples.Count).MinBy(i => Math.Abs(X(i) - x)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Pick(e.GetPosition(this).X);
        Focus();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (e.Pointer.Type == PointerType.Mouse) Pick(e.GetPosition(this).X);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is not (Key.Left or Key.Right) || Samples.Count == 0) return;
        SetCurrentValue(SelectedProperty, Math.Clamp(Selected + (e.Key == Key.Right ? 1 : -1), 0, Samples.Count - 1));
        e.Handled = true;
    }

    private IBrush Ink(string id, IBrush fallback) =>
        this.TryFindResource(id, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (Samples.Count == 0 || w < 90 || h < 50) return;
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var muted = Ink("App.TextSecondary", Brushes.SlateGray);
        var accent = Ink("App.Local", Brushes.Teal);
        var line = new Pen(accent, 1.6);
        var step = new Pen(Ink("Glass.Rim", Brushes.Gray), 1);
        double hi = Math.Ceiling(Samples.Max(x => x.Value)) + 1;
        double lo = Math.Floor(Samples.Min(x => x.Value)) - 1;
        double Y(double v) => 10 + (h - 20) * (hi - v) / (hi - lo);
        foreach (var value in new[] { hi, (hi + lo) / 2, lo })
        {
            var text = new FormattedText($"{value:0.#}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                Typeface.Default, 11, muted);
            ctx.DrawText(text, new Point(0, Y(value) - text.Height / 2));
            ctx.DrawLine(step, new Point(43, Y(value)), new Point(w - 4, Y(value)));
        }
        Point? previous = null;
        for (var i = 0; i < Samples.Count; i++)
        {
            var p = new Point(X(i), Y(Samples[i].Value));
            if (previous is { } last && p.X - last.X < (w - 56) * .35)
                ctx.DrawLine(line, last, p);
            ctx.DrawEllipse(accent, null, p, 2.7, 2.7);
            previous = p;
        }
        if (Selected >= 0 && Selected < Samples.Count)
        {
            var p = new Point(X(Selected), Y(Samples[Selected].Value));
            ctx.DrawLine(new Pen(muted, 1), new Point(p.X, 4), new Point(p.X, h - 4));
            ctx.DrawEllipse(accent, new Pen(Ink("Glass.Ink", Brushes.White), 2), p, 5, 5);
        }
    }
}
