using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>Draw the day in one pass, with an hourly tooltip and a text equivalent.</summary>
public sealed class PacketHistogram : Control
{
    public static readonly StyledProperty<IReadOnlyList<HomeHour>?> HoursProperty =
        AvaloniaProperty.Register<PacketHistogram, IReadOnlyList<HomeHour>?>(nameof(Hours));
    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<PacketHistogram, IBrush?>(nameof(BarBrush));
    public static readonly StyledProperty<IBrush?> BaselineBrushProperty =
        AvaloniaProperty.Register<PacketHistogram, IBrush?>(nameof(BaselineBrush));

    public IReadOnlyList<HomeHour>? Hours { get => GetValue(HoursProperty); set => SetValue(HoursProperty, value); }
    public IBrush? BarBrush { get => GetValue(BarBrushProperty); set => SetValue(BarBrushProperty, value); }
    public IBrush? BaselineBrush { get => GetValue(BaselineBrushProperty); set => SetValue(BaselineBrushProperty, value); }

    static PacketHistogram() => AffectsRender<PacketHistogram>(HoursProperty, BarBrushProperty, BaselineBrushProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == HoursProperty)
        {
            AutomationProperties.SetHelpText(this, string.Join(Environment.NewLine, (Hours ?? []).Select(h => h.Description)));
            ToolTip.SetTip(this, null);
        }
    }

    internal string? DescriptionAt(double x)
    {
        if (Hours is not { Count: > 0 } hours || x < 0 || x >= Bounds.Width) return null;
        return hours[Math.Min(hours.Count - 1, (int)(x * hours.Count / Bounds.Width))].Description;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var tip = DescriptionAt(e.GetPosition(this).X);
        if (!Equals(ToolTip.GetTip(this), tip)) ToolTip.SetTip(this, tip);
    }

    public override void Render(DrawingContext context)
    {
        if (Hours is not { Count: > 0 } hours || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var width = Bounds.Width / hours.Count;
        var bar = Math.Max(width / 3, width - 3);
        var margin = (width - bar) / 2;
        if (BaselineBrush is { } baseline)
        {
            using var opacity = context.PushOpacity(0.3);
            for (int i = 0; i < hours.Count; i++)
                context.DrawRectangle(baseline, null, new Rect(i * width + margin, Bounds.Height - 2, bar, 2), 2, 2);
        }

        for (int i = 0; i < hours.Count; i++)
        {
            var height = Math.Min(hours[i].Height, Bounds.Height);
            if (height > 0)
                context.DrawRectangle(BarBrush, null, new Rect(i * width + margin, Bounds.Height - height, bar, height), 3, 3);
        }
    }
}
