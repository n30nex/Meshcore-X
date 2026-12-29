using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>Selection uses the tab's existing fade. Unread and radio cues only
/// pulse once when something changes. No timers.</summary>
public sealed class IconHalo : Border
{
    protected override Type StyleKeyOverride => typeof(Border);

    public static readonly StyledProperty<int> CountProperty =
        AvaloniaProperty.Register<IconHalo, int>(nameof(Count));
    public static readonly StyledProperty<string?> LinkProperty =
        AvaloniaProperty.Register<IconHalo, string?>(nameof(Link));
    public static readonly StyledProperty<bool> ReceivingProperty =
        AvaloniaProperty.Register<IconHalo, bool>(nameof(Receiving));

    public int Count { get => GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public string? Link { get => GetValue(LinkProperty); set => SetValue(LinkProperty, value); }
    public bool Receiving { get => GetValue(ReceivingProperty); set => SetValue(ReceivingProperty, value); }

    public IconHalo() => IsHitTestVisible = false;

    private long _nextPulse;

    // The theme manager updates brush colours in place. A BoxShadow stores a
    // colour value, so refresh its snapshot when the palette changes.
    private void RefreshColour()
    {
        if (Background is ISolidColorBrush tint)
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 9, Spread = 2, Color = tint.Color });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Appearance.Changed += RefreshColour;
        RefreshColour();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Appearance.Changed -= RefreshColour;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BackgroundProperty)
            RefreshColour();
        else if ((change.Property == CountProperty && Count > change.GetOldValue<int>()) ||
                 (change.Property == LinkProperty && change.OldValue is string && Link != null) ||
                 (change.Property == ReceivingProperty && Receiving))
        {
            Pulse();
        }
    }

    private void Pulse()
    {
        var now = Environment.TickCount64;
        if (now < _nextPulse || !IsLoaded || !IsEffectivelyVisible || !Appearance.MotionEnabled ||
            AppHost.Core?.Messages is not { AppIsForeground: true, ScreenLocked: false } ||
            TopLevel.GetTopLevel(this) is Window { IsActive: false } or Window { WindowState: WindowState.Minimized })
            return;
        _nextPulse = now + 700;
        Transitions = null;
        Opacity = .45;
        Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(450) }
        };
        Opacity = 0;
    }
}
