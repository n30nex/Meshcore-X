using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Controls;

/// <summary>Brief launch overlay. No deferred radio operations, view initialization or data updates.</summary>
public sealed class StartupSplash : Control
{
    public const double TotalDuration = 1100;
    private readonly Stopwatch _clock = new();
    private readonly NetworkLeaf.Paint _leaf = new();
    private readonly Pen _wave = new(new SolidColorBrush(Appearance.Primary), 1.6);
    private readonly Pen _echo = new(new SolidColorBrush(Appearance.Secondary), 1.4);
    private readonly IBrush _background = new SolidColorBrush(Appearance.Background);
    private readonly IBrush _glow = new RadialGradientBrush
    {
        GradientStops = { new GradientStop(Appearance.Primary, 0),
            new GradientStop(Color.FromArgb(0, Appearance.Primary.R, Appearance.Primary.G, Appearance.Primary.B), 1) }
    };
    private FormattedText? _wordmark;
    private IDisposable? _deadline;
    private bool _finished, _still, _soundPlaying;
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
        _still = !Appearance.MotionEnabled;
        _clock.Start();
        // Animation frames may stop entirely when the app loses its surface.
        _deadline = DispatcherTimer.RunOnce(Skip, TimeSpan.FromMilliseconds(_still ? 420 : TotalDuration));
        InvalidateVisual();
        if (_still) return;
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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        e.Handled = true;
        Skip();
    }

    private static double Ease(double value)
    {
        var p = Math.Clamp(value, 0, 1);
        return p * p * (3 - 2 * p);
    }

    public override void Render(DrawingContext context)
    {
        var (w, h) = (Bounds.Width, Bounds.Height);
        if (w <= 0 || h <= 0 || _finished) return;
        var t = FrozenTime ?? (_still ? 700 : _clock.Elapsed.TotalMilliseconds);
        if (t >= TotalDuration) return;
        var size = Math.Min(158, Math.Min(w, h) * .28);
        var centre = new Point(w / 2, h / 2 - size * .21);
        using var opacity = context.PushOpacity(1 - Ease((t - 805) / 295));
        context.FillRectangle(_background, new Rect(Bounds.Size));

        if (!Appearance.IsOled)
        {
            using var glow = context.PushOpacity(.13);
            var r = size * 1.8;
            context.FillRectangle(_glow, new Rect(centre.X - r, centre.Y - r, r * 2, r * 2));
        }
        if (!_still)
        {
            Ring(_wave, 105);
            Ring(_echo, 265);
        }

        var reveal = 1 - Math.Pow(1 - Math.Min(t / 530, 1), 3);
        using (context.PushOpacity(.25 + .75 * reveal))
            NetworkLeaf.Draw(context, _leaf, centre, size * (.76 + .24 * reveal), Ease((t - 105) / 395));

        _wordmark ??= new FormattedText("MeshCore-XCAN", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: FontWeight.SemiBold), 24,
            this.TryFindResource("App.Text", ActualThemeVariant, out var ink) && ink is IBrush brush
                ? brush : _leaf.Fill);
        var factor = size / 128;
        var caption = Ease((t - 165) / 315);
        using var captionOpacity = context.PushOpacity(caption);
        using var transform = context.PushTransform(Matrix.CreateScale(factor, factor) *
            Matrix.CreateTranslation(centre.X, centre.Y + size * (.92 + .06 * (1 - caption))));
        context.DrawText(_wordmark, new Point(-_wordmark.Width / 2, 0));

        void Ring(IPen pen, double start)
        {
            var p = (t - start) / 725;
            if (p is <= 0 or >= 1) return;
            var r = size * (.37 + .51 * (1 - (1 - p) * (1 - p)));
            using var alpha = context.PushOpacity(.69 * Ease(p * 5) * (1 - p));
            context.DrawEllipse(null, pen, centre, r, r);
        }
    }
}
