using System.Diagnostics;
using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>Brief launch overlay. No deferred radio operations, view initialization or data updates.</summary>
public sealed class StartupSplash : Control
{
    public const double TotalDuration = 650;
    public StartupSplash() => IsHitTestVisible = false;
    private readonly Stopwatch _clock = new();
    private Control? _leaf;
    private Control? _radio;
    private readonly IBrush _spark = new SolidColorBrush(Appearance.Primary);
    private readonly Pen _wave = new(new SolidColorBrush(Appearance.Primary), 1.6);
    private readonly Pen _echo = new(new SolidColorBrush(Appearance.Secondary), 1.4);
    private IDisposable? _deadline;
    private bool _finished, _soundPlaying;
    private long _lastFrame;

    public event Action? Finished;
    public double? FrozenTime { get; set; }
    public bool Sound { get; set; }
    public static Action<byte[]>? PlayWav { get; set; }
    public static Action? StopWav { get; set; }

    internal static StartupSplash? Show(Panel root, bool autoStart = true)
    {
        if (root.Children.OfType<StartupSplash>().Any()) return null;
        var splash = new StartupSplash { Sound = AppHost.Core?.Settings.Current.StartupSound == true, ZIndex = 10_000 };
        if (root is Grid grid)
        {
            Grid.SetRowSpan(splash, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(splash, Math.Max(1, grid.ColumnDefinitions.Count));
        }
        splash.Finished += () => root.Children.Remove(splash);
        root.Children.Add(splash);
        if (autoStart) Dispatcher.UIThread.Post(splash.Start, DispatcherPriority.Loaded);
        return splash;
    }

    public void Start()
    {
        if (_finished || _clock.IsRunning || FrozenTime.HasValue) return;
        if (!Appearance.MotionEnabled) { Skip(); return; }
        // The window and mobile host include different safe areas. Track the
        // real controls instead of assuming a fixed title bar or window size.
        var shell = TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<Views.ShellView>().FirstOrDefault();
        _leaf = shell?.FindControl<Control>("BrandMark");
        _radio = shell?.FindControl<Control>("ConnectionDetails");
        _clock.Start();
        // Animation frames may stop entirely when the app loses its surface.
        _deadline = DispatcherTimer.RunOnce(Skip, TimeSpan.FromMilliseconds(TotalDuration));
        InvalidateVisual();
        if (Sound && PlayWav is { } play)
        {
            try { play(StartupSound.Wav); _soundPlaying = true; }
            catch { /* Sound is optional. */ }
        }
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    public void Skip()
    {
        if (_finished) return;
        _finished = true;
        _clock.Stop();
        _deadline?.Dispose();
        _deadline = null;
        if (_soundPlaying)
        {
            try { StopWav?.Invoke(); } catch { /* The audio device may be gone. */ }
        }
        Finished?.Invoke();
        Finished = null;
    }

    private void OnFrame(TimeSpan time)
    {
        if (_finished) return;
        var elapsed = _clock.ElapsedMilliseconds;
        if (elapsed >= TotalDuration || !IsEffectivelyVisible || !Appearance.MotionEnabled ||
            TopLevel.GetTopLevel(this) is not { } host || host is Window { WindowState: WindowState.Minimized })
        {
            Skip();
            return;
        }
        // Avoid spending additional CPU time on high-refresh panels.
        if (elapsed - _lastFrame >= 15)
        {
            _lastFrame = elapsed;
            InvalidateVisual();
        }
        host.RequestAnimationFrame(OnFrame);
    }

    private static double Ease(double value)
    {
        var p = Math.Clamp(value, 0, 1);
        return p * p * (3 - 2 * p);
    }

    public override void Render(DrawingContext context)
    {
        if (_finished || !Appearance.MotionEnabled || Bounds.Width < 80) return;
        double time = FrozenTime ?? _clock.Elapsed.TotalMilliseconds;
        if (time <= 0 || time >= TotalDuration) return;
        Point start = _leaf?.TranslatePoint(new Point(16, 16), this) ?? new Point(32, 29);
        Point end = _radio?.TranslatePoint(new Point(8, _radio.Bounds.Height / 2), this)
                    ?? new Point(Bounds.Width - 64, 29);
        var track = Math.Max(start.Y, end.Y) + 23;
        double progress = Ease((time - 55) / 475);
        using var fade = context.PushOpacity(Ease(time / 75) * (1 - Ease((time - 520) / 130)));
        if (time < 250)
        {
            using var alpha = context.PushOpacity(1 - time / 250);
            double r = 12 + 10 * Ease(time / 250);
            context.DrawEllipse(null, _wave, start, r, r);
        }
        for (var i = 4; i >= 0; i--)
        {
            double p = progress - i * .014;
            if (p < 0) continue;
            double y = track - (track - start.Y) * (1 - Ease(p * 8)) - (track - end.Y) * Ease((p - .875) * 8);
            double size = 3 - i * .45;
            using var opacity = context.PushOpacity(.9 - i * .17);
            context.DrawEllipse(_spark, null, new Point(start.X + p * (end.X - start.X), y), size, size);
        }
        if (time > 480)
        {
            double r = 4 + 12 * Ease((time - 480) / 170);
            context.DrawEllipse(null, _echo, end, r, r);
        }
    }
}
