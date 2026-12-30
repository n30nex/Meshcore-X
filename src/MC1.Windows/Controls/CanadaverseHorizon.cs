using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.ViewModels;
using SkiaSharp;
using Page = MC1.Windows.ViewModels.Page;

namespace MC1.Windows.Controls;

/// <summary>A native interpretation of the solar horizon on canadaverse.org. The colour
/// field comes from the shell. Only the particle layer changes between frames.</summary>
public sealed class CanadaverseHorizon : Control
{
    public static readonly StyledProperty<WorkspaceBackdrop> ModeProperty =
        AvaloniaProperty.Register<CanadaverseHorizon, WorkspaceBackdrop>(nameof(Mode));
    public static readonly StyledProperty<Page> TabProperty =
        AvaloniaProperty.Register<CanadaverseHorizon, Page>(nameof(Tab));

    public WorkspaceBackdrop Mode { get => GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public Page Tab { get => GetValue(TabProperty); set => SetValue(TabProperty, value); }

    private readonly DispatcherTimer _timer = new(DispatcherPriority.ApplicationIdle);
    private readonly Stopwatch _elapsed = new();
    private TopLevel? _host;
    private bool _foreground = true;
    internal bool InForeground
    {
        get => _foreground;
        set
        {
            if (value == _foreground) return;
            _foreground = value;
            UpdatePlayback();
        }
    }
    private long _checkAfter;
    private long _lastTick;
    private float _animationTime;
    // The slow-moving background has its own clock. Keep scrolling, transitions
    // and input at the native refresh rate even on high-density phone displays.
    private static readonly bool Mobile = OperatingSystem.IsAndroid();
    // Invalidating the translucent backdrop composites every card above it.
    // Ease into ambient motion after launch. Phones keep moving while reading.
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(1000d / 12);
    private static readonly TimeSpan PhoneAmbient = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PhoneReading = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Ambient = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan Reading = TimeSpan.FromMilliseconds(950);
    private long _ambientAfter;
    private long _yieldUntil;
    private long _restAfter;
    private bool _resting;
    // A keystroke in Chats should never start a new burst of full-window
    // repaints. Home keeps the initial animation, then eases into ambient motion.
    internal static int RestDelay(bool reading) => reading ? 4500 : 9000;
    internal static bool ShouldRest(bool mobile, long now, long until) => !mobile && now >= until;

    internal void YieldForInput()
    {
        // No queued frames or restartable timers during a scroll or channel switch.
        var now = Environment.TickCount64;
        _yieldUntil = now + 250;
        if (Mobile) return;
        _restAfter = now + RestDelay(Tab == Page.Chats);
        if (_resting) UpdatePlayback();
    }

    internal static TimeSpan FrameInterval(bool mobile, bool ambient, bool reading = false) =>
        mobile ? !ambient ? Frame : reading ? PhoneReading : PhoneAmbient
               : reading ? Reading : ambient ? Ambient : Frame;
    private static readonly TimeSpan CheckMotion = TimeSpan.FromSeconds(2);

    public CanadaverseHorizon()
    {
        IsHitTestVisible = false;
        Focusable = false;
        _timer.Tick += Tick;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    internal bool HorizonRunning => _elapsed.IsRunning;
    internal double? SampleSeconds { get; private set; }

    // The screen harness can advance the same renderer without a wall-clock dependency.
    internal void Sample(double? seconds)
    {
        SampleSeconds = seconds;
        UpdatePlayback();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Services.Appearance.Changed += UpdatePlayback;
        _host = TopLevel.GetTopLevel(this);
        if (_host != null) _host.PropertyChanged += WindowChanged;
        UpdatePlayback();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Services.Appearance.Changed -= UpdatePlayback;
        if (_host != null) _host.PropertyChanged -= WindowChanged;
        _host = null;
        UpdatePlayback();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModeProperty || change.Property == TabProperty || change.Property == IsVisibleProperty ||
            (change.Property == OpacityProperty && (change.GetOldValue<double>() > 0) != (Opacity > 0)))
        {
            UpdatePlayback();
            // The tab controls playback, but doesn't change the sky itself.
            if (change.Property != TabProperty) InvalidateVisual();
        }
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == Window.IsActiveProperty || change.Property == Window.WindowStateProperty ||
            change.Property == IsVisibleProperty) UpdatePlayback();
    }

    internal static bool CanPlay(WorkspaceBackdrop mode, Page tab, bool visible, bool active, bool minimized) =>
        mode == WorkspaceBackdrop.Horizon && tab is not (Page.Map or Page.CoreScope) &&
        visible && active && !minimized;

    private void UpdatePlayback()
    {
        var waking = _resting;
        _resting = false;
        if (_host == null || !IsVisible || Mode is WorkspaceBackdrop.Glass or WorkspaceBackdrop.Carto ||
            Services.Appearance.Brightness <= 0)
        {
            // Release both the glow and last frame even if no further paint is scheduled.
            _cache?.Dispose();
            _cache = null;
        }
        var window = _host as Window;
        if (_host == null || SampleSeconds.HasValue || !InForeground ||
            !Services.Appearance.AllowMotion || Services.Appearance.Brightness == 0 ||
            !CanPlay(Mode, Tab, IsEffectivelyVisible && _host.IsVisible,
                     window?.IsActive ?? true, window?.WindowState == WindowState.Minimized))
        {
            _timer.Stop();
            _elapsed.Stop();
            _cache?.SetResting(true);
            return;
        }
        // Changes to the system animation preference take effect while the app is open.
        var motion = AppHost.SystemAnimationsEnabled?.Invoke() ?? true;
        if (motion)
        {
            if (!_elapsed.IsRunning)
            {
                _lastTick = _elapsed.ElapsedMilliseconds;
                // Resuming after a reading pause shouldn't replay the startup burst.
                _ambientAfter = Environment.TickCount64 + (waking ? 0 : 1200);
                _restAfter = Environment.TickCount64 + RestDelay(Tab == Page.Chats);
            }
            _elapsed.Start();
        }
        else _elapsed.Stop();
        _cache?.SetResting(!motion);
        if (!Mobile && Tab == Page.Chats)
            _restAfter = Math.Min(_restAfter, Environment.TickCount64 + RestDelay(true));
        var interval = motion ? FrameInterval(Mobile, Environment.TickCount64 >= _ambientAfter, Tab == Page.Chats) : CheckMotion;
        if (_timer.Interval != interval) _timer.Interval = interval;
        _checkAfter = Environment.TickCount64 + 1900;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Tick(object? sender, EventArgs args)
    {
        var now = Environment.TickCount64;
        // Stop the clock itself when a desktop is left reading. Pointer/key input,
        // navigation and activation wake it. No wake-up polls or catch-up frames.
        if (_elapsed.IsRunning && ShouldRest(Mobile, now, _restAfter))
        {
            _timer.Stop();
            _elapsed.Stop();
            _resting = true;
            _cache?.SetResting(true);
            return;
        }
        if (now >= _checkAfter || (_timer.Interval == Frame && now >= _ambientAfter)) UpdatePlayback();
        if (_elapsed.IsRunning && TryAdvanceFrame(_elapsed.ElapsedMilliseconds) &&
            Environment.TickCount64 >= _yieldUntil) InvalidateVisual();
    }

    internal bool TryAdvanceFrame(long now)
    {
        // A slow paint or chat layout can already have used the next frame's
        // budget. Allow a free tick before invalidating the whole window again.
        // The clock keeps running, so the next on-time frame resumes in sync.
        var gap = now - _lastTick;
        _lastTick = now;
        if (gap > Math.Max(Frame.TotalMilliseconds, _timer.Interval.TotalMilliseconds) * 1.5) return false;
        _animationTime = (now % 86_400_000) / 1000f;
        return true;
    }

    private SkyCache? _cache;

    public override void Render(DrawingContext context)
    {
        if (_host == null || !IsVisible || Services.Appearance.Brightness <= 0 ||
            Mode is WorkspaceBackdrop.Glass or WorkspaceBackdrop.Carto || Bounds.Width < 1 || Bounds.Height < 1) return;
        var seconds = SampleSeconds ?? _animationTime;
        if (_cache == null)
        {
            _cache = new();
            _cache.SetResting(!_elapsed.IsRunning && !SampleSeconds.HasValue);
        }
        context.Custom(new SkyFrame(_cache, new Rect(Bounds.Size),
            (float)(seconds % 86400), ActualThemeVariant == ThemeVariant.Dark));
    }

    private sealed class SkyFrame(SkyCache cache, Rect bounds, float time, bool dark) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        public void Dispose() { }
        public bool Equals(ICustomDrawOperation? other) => other is SkyFrame frame &&
            frame.Cache == cache && frame.Bounds == Bounds && frame.Time == time && frame.Dark == dark;
        private SkyCache Cache => cache;
        private float Time => time;
        private bool Dark => dark;

        public void Render(ImmediateDrawingContext context)
        {
            // On backends without Skia the original glass waves remain available.
            using var surface = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease();
            if (surface == null) return;
            cache.Draw(surface.SkCanvas, (float)bounds.Width, (float)bounds.Height, time, dark);
        }
    }

    // Bound both CPU particle blending and the texture upload per frame. Only
    // the translucent particle texture is subsampled, never the text or glass.
    private static readonly int Batch = Mobile ? 112 : 176;
    private static readonly int MaxPixels = Mobile ? 540_000 : 460_800;
    private static readonly float[] Noise = MakeNoise();
    private static readonly (float Angle, float Sin, float Cos)[] Angles = MakeAngles();

    private static (float, float, float)[] MakeAngles()
    {
        var angles = new (float, float, float)[22 * Batch];
        for (int i = 0; i < angles.Length; i++)
        {
            float a = MathF.PI * (.026f + .948f * (i % Batch + Noise[i & 4095]) / Batch);
            var (s, c) = MathF.SinCos(a);
            angles[i] = (a, s, c);
        }
        return angles;
    }

    private static float[] MakeNoise()
    {
        var random = new Random(7329);
        var result = new float[4096];
        for (var i = 0; i < result.Length; i++) result[i] = random.NextSingle();
        return result;
    }

    // Draw operations can outlive a view. Retire the cache with its owner and
    // ignore stale render commands instead of pinning textures on the render thread.
    internal sealed class SkyCache : IDisposable
    {
        private readonly object _gate = new();
        private SkyLayer? _layer;
        private bool _disposed;

        // A stationary scene only needs the final image. A delayed render
        // command must also observe the current ownership of scratch pixels.
        private bool _resting;
        internal bool HasScratch { get { lock (_gate) return _layer?.HasBase == true; } }
        internal void SetResting(bool value)
        {
            lock (_gate)
            {
                _resting = value;
                if (value) _layer?.ReleaseBase();
            }
        }

        // True only when the particle layer was regenerated.
        internal bool Draw(SKCanvas canvas, float w, float h, float seconds, bool dark)
        {
            lock (_gate)
            {
                if (_disposed || w < 1 || h < 1) return false;
                var matrix = canvas.TotalMatrix;
                float dpi = Math.Max(Math.Abs(matrix.ScaleX), Math.Abs(matrix.ScaleY));
                float scale = Math.Min(Math.Clamp(dpi, 1, Mobile ? 1.25f : 2), MathF.Sqrt(MaxPixels / (w * h)));
                int width = Math.Max(1, (int)MathF.Round(w * scale));
                int height = Math.Max(1, (int)MathF.Round(h * scale));
                if (_layer == null || !_layer.Matches(width, height, w, h, dark))
                {
                    _layer?.Dispose();
                    _layer = null;
                    _layer = new SkyLayer(width, height, w, h, dark);
                }
                bool changed = _layer.Paint(canvas, seconds);
                if (_resting) _layer.ReleaseBase();
                return changed;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _layer?.Dispose();
                _layer = null;
            }
        }
    }

    private sealed class SkyLayer : IDisposable
    {
        private readonly SKImageInfo _info;
        private SKBitmap? _corona;
        private SKPixmap? _basePixels;
        private readonly SKPaint _blit = new() { FilterQuality = SKFilterQuality.Low };
        private readonly float _w, _h;
        private readonly bool _dark;
        private float _time = float.NaN;
        private SKImage? _snapshot;

        public bool Matches(int width, int height, float w, float h, bool dark) =>
            _info.Width == width && _info.Height == height && _w == w && _h == h && _dark == dark;

        public SkyLayer(int width, int height, float w, float h, bool dark)
        {
            (_w, _h, _dark) = (w, h, dark);
            _info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        }

        private SKPixmap BasePixels()
        {
            if (_basePixels != null) return _basePixels;
            int width = _info.Width, height = _info.Height;
            _corona = new SKBitmap(_info);
            using var canvas = new SKCanvas(_corona);
            canvas.Clear(SKColors.Transparent);
            var sun = new SKPoint(width * (_w < 760 ? .70f : .67f), height * .955f);
            float radius = Math.Min(width * .415f, height * .54f);
            using var light = SKShader.CreateRadialGradient(sun, radius * 1.47f,
                [new SKColor(244, 86, 23, 0), new SKColor(249, 72, 34, 18), new SKColor(255, 133, 46, _dark ? (byte)68 : (byte)86),
                 new SKColor(253, 109, 58, 19), new SKColor(241, 85, 37, 0)],
                [0f, .53f, .68f, .76f, 1f], SKShaderTileMode.Clamp);
            using var glow = new SKPaint { Shader = light, IsAntialias = true };
            canvas.DrawCircle(sun, radius * 1.47f, glow);
            return _basePixels = _corona.PeekPixels();
        }

        public bool HasBase => _corona != null;
        public void ReleaseBase()
        {
            _basePixels?.Dispose();
            _basePixels = null;
            _corona?.Dispose();
            _corona = null;
        }

        public bool Paint(SKCanvas canvas, float seconds)
        {
            bool refresh = _time != seconds;
            if (refresh)
            {
                // Publish the pixels themselves. FromBitmap copies mutable input,
                // which used to keep a third full-sized buffer and copy it each tick.
                using var frame = new SKBitmap(_info);
                using var view = frame.PeekPixels();
                var pixels = view.GetPixelSpan<uint>();
                BasePixels().GetPixelSpan<uint>().CopyTo(pixels);
                DrawParticles(pixels, frame.Width, frame.Height, _w, frame.Width / _w, seconds, _dark);
                frame.SetImmutable();
                var next = SKImage.FromBitmap(frame);
                _snapshot?.Dispose();
                _snapshot = next;
                _time = seconds;
            }
            canvas.DrawImage(_snapshot!, new SKRect(0, 0, _w, _h), _blit);
            return refresh;
        }

        public void Dispose()
        {
            _snapshot?.Dispose();
            ReleaseBase();
            _blit.Dispose();
        }
    }

    // Tiny round points are cheaper to blend into the layer than to send to the
    // GPU as thousands of individual anti-aliased shapes. Retain fractional positions.
    private static void Dot(Span<uint> pixels, int width, int height, float x, float y, float diameter, uint color, float opacity)
    {
        float edge = (diameter + 1) * .5f;
        int left = Math.Max(0, (int)MathF.Ceiling(x - edge - .5f));
        int top = Math.Max(0, (int)MathF.Ceiling(y - edge - .5f));
        int right = Math.Min(width - 1, (int)(x + edge - .5f));
        int bottom = Math.Min(height - 1, (int)(y + edge - .5f));
        const uint mask = 0x00ff00ff;
        for (int j = top; j <= bottom; j++)
        {
            float dy = j + .5f - y;
            for (int i = left; i <= right; i++)
            {
                float dx = i + .5f - x;
                float coverage = edge - MathF.Sqrt(dx * dx + dy * dy);
                if (coverage <= 0) continue;
                uint alpha = (uint)(Math.Min(1, coverage) * opacity + .5f);
                uint inverse = 256 - alpha;
                ref uint dest = ref pixels[j * width + i];
                // Source-over on premultiplied BGRA. Combine red/blue and green/alpha in parallel.
                uint rb = ((color & mask) * alpha + (dest & mask) * inverse + 0x800080) >> 8;
                uint ga = ((color >> 8 & mask) * alpha + (dest >> 8 & mask) * inverse + 0x800080);
                dest = (rb & mask) | (ga & (mask << 8));
            }
        }
    }

    private static void DrawParticles(Span<uint> pixels, int width, int height, float logicalWidth, float density,
        float seconds, bool dark)
    {
        float w = width, h = height;
        float t = seconds * .36f;
        float x0 = w * (logicalWidth < 760 ? .70f : .67f);
        float y0 = h * .955f;
        float radius = Math.Min(w * .415f, h * .54f);
        // Slightly wider and brighter motes preserve contrast at half density.
        float scale = Math.Clamp(logicalWidth / 1160, .84f, 1.35f) * density * (Mobile ? 1.12f : 1f);
        float intensity = (dark ? 1f : .78f) * (Mobile ? 1.4f : 1.10f);
        var amber = new SKColor(255, 151, 57);
        var gold = new SKColor(255, 203, 112);
        var fire = new SKColor(255, 91, 43);
        var aqua = dark ? new SKColor(70, 240, 237) : new SKColor(0, 154, 192);
        var ocean = dark ? new SKColor(54, 153, 255) : new SKColor(38, 115, 214);
        var violet = dark ? new SKColor(159, 128, 255) : new SKColor(108, 83, 211);

        // Rotate the prominence pattern at the rim independently of the points inside it.
        for (int k = 0; k < 22; k++)
        {
            bool rim = k < 10;
            uint color = (uint)(k < 2 ? gold : k < 9 ? amber : fire);
            float diameter = (k < 2 ? 1.95f : 1.35f) * scale;
            float alpha = (rim ? 115 - 5 * k : 42 - k) * intensity;
            for (int i = 0; i < Batch; i++)
            {
                int n = (k * Batch + i) & 4095;
                var (angle, s, c) = Angles[k * Batch + i];
                float heat = rim ? .5f + .5f * MathF.Sin(12 * angle + t + 1.7f * MathF.Sin(7 * angle - t * .57f)) : 0;
                float d = Noise[(n + 1159) & 4095];
                float r = rim ? .988f + d * d * d * d * (.03f + heat * (k < 6 ? .055f : .21f))
                              : .99f - (k - 9) * .031f + .012f * MathF.Sin(8 * angle + t * .6f + k);
                Dot(pixels, width, height, x0 + c * radius * r, y0 - s * radius * r, diameter, color, alpha);
            }
        }

        // Two independent travelling wave fronts, with sparse motes carried beyond each crest.
        for (int row = 0; row < 32; row++)
        {
            float depth = (row % 16) / 15f;
            bool far = row >= 16;
            float drift = t * (.018f + depth * .009f);
            float spark = .5f + .5f * MathF.Cos(depth * 6f + t * 2);
            var tint = far ? (row % 3 == 0 ? ocean : violet) : (row % 4 == 0 ? ocean : aqua);
            float diameter = (1.25f + .7f * spark) * scale;
            float alpha = (45 + 58 * spark) * intensity;
            for (int i = 0; i < Batch; i++)
            {
                int n = (row * 173 + i) & 4095;
                float u = (i + Noise[n]) / Batch + drift;
                u -= MathF.Floor(u);
                float phase = 10 * u + depth * 2.3f + t * .85f;
                float rise = far
                    ? .70f + .155f * MathF.Sin(11 * u - t + depth * 2.2f) + depth * .14f + .033f * MathF.Sin(27 * u + t)
                    : .585f + depth * .30f + .115f * MathF.Sin(phase) + .089f * MathF.Sin(phase * 1.75f - depth * 3.2f - t * 1.31f);
                float scatter = Noise[(n + 821) & 4095] - .5f;
                float spread = Noise[(n + 1607) & 4095];
                rise += scatter * (.007f + .22f * spread * spread * spread * spread * spread);
                Dot(pixels, width, height, w * u, h * rise, diameter, (uint)tint, alpha);
            }
        }
        for (int k = 0; k < 3; k++)
        {
            float alpha = (52 + 25 * MathF.Sin(t * 2 + k * 2)) * intensity;
            float diameter = (k == 1 ? 1.15f : 1.85f) * scale;
            for (int i = 0; i < Batch; i++)
            {
                int n = k * Batch + i;
                float y = Noise[n] - t * .018f;
                y -= MathF.Floor(y);
                Dot(pixels, width, height, w * Noise[n + 1740], h * y, diameter, (uint)(k == 0 ? gold : aqua), alpha);
            }
        }
    }
}
