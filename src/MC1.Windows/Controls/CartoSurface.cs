using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using Station = MC1.Windows.Services.CartoFeed.Station;

namespace MC1.Windows.Controls;

// Three retained layers. Only the short-lived packet trails redraw at animation speed.
public sealed partial class CartoSurface : Control
{
    public static readonly StyledProperty<string> RegionProperty =
        AvaloniaProperty.Register<CartoSurface, string>(nameof(Region), "");
    public static readonly StyledProperty<double> LatitudeProperty =
        AvaloniaProperty.Register<CartoSurface, double>(nameof(Latitude), double.NaN);
    public static readonly StyledProperty<double> LongitudeProperty =
        AvaloniaProperty.Register<CartoSurface, double>(nameof(Longitude), double.NaN);
    public static readonly StyledProperty<int> HoursProperty =
        AvaloniaProperty.Register<CartoSurface, int>(nameof(Hours), 0);
    public static readonly StyledProperty<bool> PausedProperty =
        AvaloniaProperty.Register<CartoSurface, bool>(nameof(Paused), false);
    public static readonly StyledProperty<bool> WallpaperProperty =
        AvaloniaProperty.Register<CartoSurface, bool>(nameof(Wallpaper), false);
    public static readonly StyledProperty<bool> ActiveProperty =
        AvaloniaProperty.Register<CartoSurface, bool>(nameof(Active), true);
    public static readonly StyledProperty<string> LayerIdProperty =
        AvaloniaProperty.Register<CartoSurface, string>(nameof(LayerId), "Dark");
    public static readonly DirectProperty<CartoSurface, string> StatusProperty =
        AvaloniaProperty.RegisterDirect<CartoSurface, string>(nameof(Status), c => c.Status);
    public static readonly DirectProperty<CartoSurface, int> LinkCountProperty =
        AvaloniaProperty.RegisterDirect<CartoSurface, int>(nameof(LinkCount), c => c.LinkCount);

    public string Region { get => GetValue(RegionProperty); set => SetValue(RegionProperty, value); }
    public double Latitude { get => GetValue(LatitudeProperty); set => SetValue(LatitudeProperty, value); }
    public double Longitude { get => GetValue(LongitudeProperty); set => SetValue(LongitudeProperty, value); }
    public int Hours { get => GetValue(HoursProperty); set => SetValue(HoursProperty, value); }
    public bool Paused { get => GetValue(PausedProperty); set => SetValue(PausedProperty, value); }
    public bool Wallpaper { get => GetValue(WallpaperProperty); set => SetValue(WallpaperProperty, value); }
    public bool Active { get => GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public string LayerId { get => GetValue(LayerIdProperty); set => SetValue(LayerIdProperty, value); }
    public string Status => _status;
    public int LinkCount => _linkCount;
    public double CenterLatitude => _map.CenterLatitude;
    public double CenterLongitude => _map.CenterLongitude;
    public double Zoom => _map.Zoom;
    public event Action<string>? StatusChanged;

    private sealed class Layer(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext context) => draw(context);
    }

    private readonly MapControl _map = new() { IsInteractive = false, IsVisible = false };
    private readonly Layer _history, _motion;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly CartoTrailQueue _trails = new();
    private readonly Dictionary<string, Point> _projected = [];
    private readonly List<(Point Point, bool Observer)> _points = [];
    private readonly List<(Point From, Point To, IPen Pen)> _links = [];
    private Visual[] _ancestors = [];
    private TopLevel? _host;
    private CartoViewModel? _owner;
    private double _defaultLat, _defaultLon, _fitZoom;
    private bool _projectionQueued;
    private string _status = "Connecting";
    private int _linkCount;
    private bool _running, _outside, _dirty, _hasCentre, _animate;
    private long _refresh, _nextCheck;
    private string _code = "";

    public CartoSurface()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _history = new Layer(DrawHistory);
        _motion = new Layer(DrawMotion);
        if (!CartoViewModel.Available) return;
        foreach (Control child in new Control[] { _map, _history, _motion })
        {
            LogicalChildren.Add(child);
            VisualChildren.Add(child);
        }
        SizeChanged += (_, _) => Configure();
        _map.SizeChanged += (_, _) => RefreshHistory();
        EffectiveViewportChanged += (_, e) =>
        {
            _outside = !e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            UpdateActivity();
        };
        _timer.Tick += (_, _) => Tick();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in VisualChildren) ((Control)child).Measure(availableSize);
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in VisualChildren) ((Control)child).Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!CartoViewModel.Available) return;
        Appearance.Changed += UpdateActivity;
        _host = TopLevel.GetTopLevel(this);
        // The Chats host can stay mounted while another page is selected.
        _ancestors = this.GetVisualAncestors().ToArray();
        foreach (var parent in _ancestors) parent.PropertyChanged += WindowChanged;
        Configure();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Appearance.Changed -= UpdateActivity;
        // Navigation can remove Home before the wheel debounce timer fires.
        SaveView();
        BindCamera(null);
        foreach (var parent in _ancestors) parent.PropertyChanged -= WindowChanged;
        _ancestors = [];
        _host = null;
        _outside = false;
        Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void WindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.IsActiveProperty || e.Property == Window.WindowStateProperty) UpdateActivity();
        else if (e.Property == IsVisibleProperty)
            Dispatcher.UIThread.Post(() => { if (_host != null) UpdateActivity(); }, DispatcherPriority.Loaded);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_host == null) return;
        var p = change.Property;
        if (p == RegionProperty || p == LatitudeProperty || p == LongitudeProperty ||
            p == LayerIdProperty || p == WallpaperProperty || p == DataContextProperty) Configure();
        else if (p == IsVisibleProperty || p == ActiveProperty || p == PausedProperty)
            UpdateActivity();
        else if (p == HoursProperty)
        {
            // Selecting a history layer can wake a static low-power mini map.
            bool running = _running;
            UpdateActivity();
            if (running && _running)
            {
                if (!Follow) CartoFeed.SetHistory(Changed, _monitor || Hours > 0);
                RefreshHistory();
                Schedule();
            }
        }
    }

    private void Configure()
    {
        if (_host == null) return;
        BindCamera(Wallpaper ? null : DataContext as CartoViewModel);
        var regionCode = BeaconRegion.NormalizeCode(Region);
        if (regionCode != _code) ResetPacketAge();
        _code = regionCode;
        var lat = Latitude;
        var lon = Longitude;
        if (!double.IsFinite(lat) || !double.IsFinite(lon))
        {
            var region = BeaconRegion.Offline.FirstOrDefault(r => r.Code == _code);
            lat = region?.Latitude ?? double.NaN;
            lon = region?.Longitude ?? double.NaN;
        }
        _hasCentre = _code.Length > 0 && lat is >= -85 and <= 85 && lon is >= -180 and <= 180;
        ClearTrails();
        if (_hasCentre)
        {
            // Frame the Kitchener–Waterloo area, including Cambridge, on small
            // cards. This is a display default only, independent of Beacon.
            (_defaultLat, _defaultLon) = !Wallpaper && _code == "YKF" ? (43.46, -80.48) : (lat, lon);
            _map.LayerId = LayerId;
            // Fixed ground footprint across Canadian latitudes, independent of the main map camera.
            double pixelsPerKm = Math.Min(Bounds.Width / 84, Bounds.Height / 58);
            _fitZoom = Math.Clamp(Math.Log2(Math.Max(1, pixelsPerKm * 40075 * Math.Cos(_defaultLat * Math.PI / 180) / MapMath.TileSize)), 1, 15);
            ApplyCamera();
        }
        UpdateActivity();
        RefreshHistory();
    }

    private void BindCamera(CartoViewModel? owner)
    {
        if (_owner == owner) return;
        if (_owner != null) _owner.MiniViewChanged -= CameraChanged;
        _owner = owner;
        if (_owner != null) _owner.MiniViewChanged += CameraChanged;
    }

    private void ApplyCamera()
    {
        var view = _visit ?? (_owner != null && _owner.Region == _code ? _owner.MiniView : null);
        _map.CenterLatitude = view?.Latitude ?? _defaultLat;
        _map.CenterLongitude = view?.Longitude ?? _defaultLon;
        _map.Zoom = Math.Clamp(_fitZoom + (view?.ZoomOffset ?? 0), 1, TileService.Layer(LayerId).MaxZoom);
    }

    private void CameraChanged()
    {
        if (!_hasCentre) return;
        ApplyCamera();
        if (!_running || _projectionQueued) return;
        // High-rate pointer motion can deliver several updates per frame.
        _projectionQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _projectionQueued = false;
            RefreshHistory();
            _motion.InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private bool CanMove => _hasCentre && _owner?.Region == _code && Bounds.Width > 0 && Bounds.Height > 0;

    public void PanBy(double dx, double dy)
    {
        if (!CanMove || !double.IsFinite(dx) || !double.IsFinite(dy) || (dx == 0 && dy == 0)) return;
        var (lat, lon) = _map.FromScreen(new Point(Bounds.Width / 2 - dx, Bounds.Height / 2 - dy));
        MoveView(new(Math.Clamp(lat, -MapMath.MaxLatitude, MapMath.MaxLatitude),
            Math.Clamp(lon, -180, 180), Zoom - _fitZoom));
    }

    public void ZoomBy(double delta, double? x = null, double? y = null)
    {
        if (!CanMove || !double.IsFinite(delta) || delta == 0) return;
        var anchor = new Point(Math.Clamp(x ?? Bounds.Width / 2, 0, Bounds.Width),
            Math.Clamp(y ?? Bounds.Height / 2, 0, Bounds.Height));
        if (!double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y)) return;
        var target = Math.Clamp(Zoom + delta, 1, TileService.Layer(LayerId).MaxZoom);
        if (target == Zoom) return;
        _map.ZoomBy(target - Zoom, anchor);
        MoveView(new(CenterLatitude, CenterLongitude, Zoom - _fitZoom));
    }

    public void ResetView()
    {
        if (_visit != null)
        {
            _visit = null;
            CameraChanged();
        }
        else if (CanMove) _owner!.MoveMini(null);
    }

    public void SaveView()
    {
        if (_visit == null && _owner != null && _owner.Region == _code) _owner.SaveMini();
    }

    // With motion and history both off a mini map only displays the tile layer.
    // Do not stream, decode or schedule network traffic that cannot be displayed.
    internal static bool StaticMini(bool lowPower, bool monitor, bool follow, int hours) =>
        lowPower && !monitor && !follow && hours == 0;

    private void UpdateActivity()
    {
        // The Android host has no Window. MobileShell supplies foreground state via Active.
        var window = _host as Window;
        bool visible = _host is { IsVisible: true } && window?.WindowState != WindowState.Minimized &&
            (!Wallpaper || (Appearance.Brightness > 0 && !Appearance.LowPower)) &&
            Active && IsEffectivelyVisible && !_outside && Bounds.Width > 0 && Bounds.Height > 0;
        _map.IsVisible = visible && _hasCentre;
        if (!visible || !_hasCentre || (window?.IsActive == false && (!_monitor || window.WindowState != WindowState.FullScreen)) || (!Follow && TileService.Instance.OfflineOnly))
        {
            Stop();
            if (visible) SetStatus(!_hasCentre ? (_code.Length == 0 ? "Choose region" : "Centre unavailable") :
                window?.IsActive == false ? "Paused" : "Offline");
            return;
        }
        if (StaticMini(Appearance.LowPower, _monitor, Follow, Hours))
        {
            Stop();
            SetStatus("Low power");
            return;
        }
        _animate = !Paused && Appearance.MotionEnabled;
        if (!_animate) ClearTrails();
        if (!_running)
        {
            _running = true;
            StartSource();
            RefreshHistory();
            Schedule();
        }
        UpdateStatus();
    }

    private void Stop()
    {
        if (!_running) return;
        _running = false;
        ResetPacketAge();
        _timer.Stop();
        StopSource();
        ClearTrails();
        _projected.Clear();
        _points.Clear();
        _links.Clear();
        ReleaseLargeBuffers();
        SetAndRaise(LinkCountProperty, ref _linkCount, 0);
        _history.InvalidateVisual();
    }

    // A hidden map can stay attached to the workspace. Retain small buffers
    // for reuse but release a whole-network viewport when it goes away.
    private void ReleaseLargeBuffers()
    {
        if (_links.Capacity >= 2048) _links.TrimExcess();
        if (_points.Capacity >= 2048) _points.TrimExcess();
        if (_projected.EnsureCapacity(0) >= 2048) _projected.TrimExcess();
        if (_pairs.EnsureCapacity(0) >= 2048) _pairs.TrimExcess();
        if (_lit.EnsureCapacity(0) >= 2048) _lit.TrimExcess();
    }

    private void SetStatus(string value)
    {
        if (SetAndRaise(StatusProperty, ref _status, value)) StatusChanged?.Invoke(value);
    }

    // Last visible packet, not the most recent event elsewhere in the country.
    // One deferred label update while idle, independent of the map animation clock.
    private long _lastPacket;
    private IDisposable? _ageWake;
    private string? _ageLabel;

    internal static string PacketAge(long ageMs) => ageMs switch
    {
        < 0 => L.T("Waiting"),
        < 10_000 => L.T("Now"),
        < 60_000 => L.F("{0}s ago", ageMs / 10_000 * 10),
        < 3_600_000 => L.F("{0}m ago", ageMs / 60_000),
        _ => L.F("{0}h ago", ageMs / 3_600_000)
    };

    private void ResetPacketAge()
    {
        _lastPacket = 0;
        _ageLabel = null;
        _ageWake?.Dispose();
        _ageWake = null;
    }

    private void NotePacket(long heard)
    {
        if (Wallpaper || ReplayHours != 0 || Paused || heard <= _lastPacket ||
            heard > World.Now + 60_000) return;
        var showNow = _lastPacket == 0 || heard - _lastPacket >= 10_000;
        _lastPacket = heard;
        if (!showNow) return;
        _ageWake?.Dispose();
        _ageWake = null;
        _ageLabel = null;
        UpdateStatus();
    }

    private string AgeStatus(string source)
    {
        if (Wallpaper) return source;
        if (_ageLabel != null) return _ageLabel;
        var age = _lastPacket == 0 ? -1 : Math.Max(0, World.Now - _lastPacket);
        if (age >= 0)
        {
            var period = age < 60_000 ? 10_000 : age < 3_600_000 ? 60_000 : 3_600_000;
            _ageWake = DispatcherTimer.RunOnce(() =>
            {
                _ageWake = null;
                _ageLabel = null;
                if (_running) UpdateStatus();
            }, TimeSpan.FromMilliseconds(Math.Max(1000, period - age % period)), DispatcherPriority.Background);
        }
        return _ageLabel = $"{source} · {PacketAge(age)}";
    }

    private void UpdateStatus()
    {
        if (Paused || ReplayHours != 0 || (!Follow && (!World.Connected || !World.Ready || World.Retrying)))
            ResetPacketAge();
        if (Follow)
        {
            SetStatus(Paused ? "Paused" : ReplayHours != 0 ? "Replay" : AgeStatus("Radio RX"));
            return;
        }
        var network = CartoFeed.Current;
        if (ReplayHours != 0)
        {
            SetStatus("Replay");
            return;
        }
        if (!network.Ready || !network.Connected) ClearTrails();
        SetStatus(Paused ? "Paused" : network.Retrying ? "Retrying" :
            !network.Ready ? "Connecting" : network.Connected ? AgeStatus(L.T("Live")) : "Feed offline");
    }

    private void Changed(CartoFeed.Hop[] hops, string? station = null, Station? location = null)
    {
        if (!_running) return;
        // Region-independent station events are frequent. A distant update cannot
        // change a compact map without history, unless a visible dot just moved away.
        if (station != null && !_monitor && Hours == 0 && !_projected.ContainsKey(station) &&
            (location == null || !new Rect(Bounds.Size).Contains(Project(location.Value)))) return;
        if (ReplayHours != 0)
        {
            if (_awaitingNetwork && World.Ready) Capture(_resume);
            return;
        }
        if (hops.Length == 0)
        {
            _dirty = true;
            UpdateStatus();
            Schedule();
            return;
        }
        bool play = _animate && World.Ready && World.Connected;
        if (!play && Hours == 0 && _focus == null && !Follow && (Paused || Wallpaper || !World.Connected)) return;
        var area = new Rect(Bounds.Size);
        var start = Environment.TickCount64;
        int count = 0;
        CartoTrailQueue.Trail? previous = null;
        foreach (var hop in hops)
        {
            if (!Matches(hop.Link)) continue;
            var a = Project(hop.From);
            var b = Project(hop.To);
            if (!area.Contains(a) && !area.Contains(b)) continue;
            if (!Follow && World.Ready && World.Connected) NotePacket(hop.Link.Heard);
            // Off-screen traffic does not dirty the retained history layer.
            if (Hours != 0 || Follow || HasFilters) _dirty = true;
            if (!play) continue;
            _trails.Append(hop, start, Follow, ref previous);
            if (++count == 12) break;
        }
        if (CompactMotion) _trails.TrimMini(start);
        else _trails.Trim(Wallpaper ? 18 : 48);
        if (count > 0 || _dirty) Schedule();
    }

    private void ClearTrails()
    {
        if (_trails.Active.Count == 0) return;
        _trails.Active.Clear();
        _motion.InvalidateVisual();
        Schedule();
    }

    internal static bool NeedsClock(bool monitor, bool follow, int hours, bool dirty, int trails) =>
        monitor || follow || hours > 0 || dirty || trails > 0;

    private void Schedule()
    {
        // A clean mini waits for the feed, camera, visibility or preference
        // events. History, radio and the expanded monitor still age on a clock.
        if (!_running || !NeedsClock(_monitor, Follow, Hours, _dirty, _trails.Active.Count))
        {
            _timer.Stop();
            return;
        }
        // Once a hop arrives, only a soft tail fades. Sample that at a lower
        // rate. Wake up in time for the next branch, even on a busy map.
        int delay = _trails.Active.Count == 0
            ? Playing ? 140 : ReplayHours > 0 && _dirty ? 80 : 900
            : _trails.FrameDelay(Environment.TickCount64, Wallpaper, _monitor, OperatingSystem.IsAndroid());
        var interval = TimeSpan.FromMilliseconds(delay);
        if (_timer.Interval != interval) _timer.Interval = interval;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        if (now >= _nextCheck)
        {
            _nextCheck = now + 900;
            UpdateActivity();
            if (!_running) return;
            if (Follow && AppHost.Core.RadioId != _radioId) _ = LoadRadioAsync();
            // An idle full map only needs the toolbar when its readout changes.
            if (_monitor && !Playing)
            {
                var summary = (Caption, Status, LinkCount);
                if (_lastSummary != summary)
                {
                    _lastSummary = summary;
                    MonitorChanged?.Invoke();
                }
            }
        }
        Advance(now);
        if ((_dirty && now - _refresh >= (Playing ? 450 : ReplayHours > 0 ? 75 : 900)) ||
            (Playing && ShowNight && now - _refresh >= 900) ||
            (ReplayHours == 0 && now - _refresh >= 30000 &&
                (Hours != 0 || Follow || HasFilters || ShowNight))) RefreshHistory();
        if (_trails.Active.Count == 0) { Schedule(); return; }
        _trails.Expire(now, TrailLife);
        _motion.InvalidateVisual();
        Schedule();
    }

    private int TrailLife => (_monitor ? Persistence : Math.Clamp(AppHost.Core.Settings.Current.CartoTrailSeconds, 1, 8)) * 1000;
    private Point Project(Station point) => _map.ToScreen(point.Lat, point.Lon);

    private void RefreshHistory()
    {
        if (!_running) return;
        _dirty = false;
        _refresh = Environment.TickCount64;
        var world = World;
        long now = Clock;
        _lit.Clear();
        _pairs.Clear();
        _focusPoint = null;
        _points.Clear();
        _links.Clear();
        var (north, south, west, east) = _map.VisibleBounds();
        bool Inside(Station n) => n.Lat >= south && n.Lat <= north && n.Lon >= west && n.Lon <= east;
        _projected.Clear();
        foreach (var (id, node) in world.Nodes)
        {
            if (!Inside(node)) continue;
            var point = Project(node);
            _projected[id] = point;
            if (id == _focus) _focusPoint = point;
            if (!Follow && !HasFilters && ReplayHours == 0) _points.Add((point, node.Observer));
        }
        bool replay = ReplayHours != 0;
        int hours = replay ? ReplayHours : Hours;
        bool lines = hours > 0 || _focus != null;
        if (!lines && _links.Capacity >= 2048) _links.TrimExcess();
        bool dark = LayerId is "Dark" or "Satellite";
        if (lines || Follow || HasFilters)
        {
            void Include(CartoFeed.Link route)
            {
                long age = now - route.Heard;
                if (age < 0 || age > (hours > 0 ? hours : 24) * 3600000L || !Matches(route) ||
                    !world.Nodes.TryGetValue(route.From, out var a) || !world.Nodes.TryGetValue(route.To, out var b) ||
                    (!Inside(a) && !Inside(b))) return;
                if (Follow || HasFilters || replay)
                {
                    _lit.Add(route.From);
                    _lit.Add(route.To);
                }
                if (!lines || route.From == route.To) return;
                // Local RX rows can arrive oldest first or reuse evicted slots.
                // Retain the newest matching colour and age for each direction.
                int index = _links.Count;
                if (Follow || replay)
                {
                    var key = (route.From, route.To);
                    if (_pairs.TryGetValue(key, out var existing))
                    {
                        if (existing.Heard >= route.Heard) return;
                        index = existing.Index;
                    }
                    _pairs[key] = (index, route.Heard);
                }
                if (!_projected.TryGetValue(route.From, out var from)) _projected[route.From] = from = Project(a);
                if (!_projected.TryGetValue(route.To, out var to)) _projected[route.To] = to = Project(b);
                int level = _focus != null ? 3 : age < 3600000 ? 0 : age < 21600000 ? 1 : 2;
                var ink = ForKind(route.Kind);
                var stroke = (from, to, (dark ? ink.Dark : ink.Light)[level]);
                if (index == _links.Count) _links.Add(stroke);
                else _links[index] = stroke;
            }
            if (replay)
            {
                for (int i = _cursor - 1; i >= 0; i--) Include(_recording[i]);
            }
            else foreach (var route in world.Links.Values) Include(route);
            foreach (var id in _lit)
                if (_projected.TryGetValue(id, out var p)) _points.Add((p, world.Nodes[id].Observer));
        }
        SetAndRaise(LinkCountProperty, ref _linkCount, _links.Count);
        _history.InvalidateVisual();
    }

    private static readonly IBrush Node = Brush.Parse("#75E3E5");
    private static readonly IBrush Observer = Brush.Parse("#F4F5FF");
    private static readonly IBrush Sky = Brush.Parse("#2807182A");
    private static readonly IBrush Glow = Brush.Parse("#39FFB939");
    private static readonly IBrush Amber = Brush.Parse("#FFC351");
    private static readonly IImmutableBrush Head = new ImmutableSolidColorBrush(Colors.White);
    private static readonly IPen Outline = new Pen(Brush.Parse("#BD062C48"), 1.3);
    // Materialise each gradient once. The frame loop reuses brushes and pens
    // for all three surface sizes, including in the light and terrain themes.
    private sealed class Ink
    {
        public readonly IImmutableBrush Body, Glow;
        public readonly ImmutablePen Halo, Pulse;
        public readonly ImmutablePen[] Ribbon = new ImmutablePen[8];
        public readonly ImmutablePen[] Rings = new ImmutablePen[5];

        public readonly IPen[] Dark, Light;

        public Ink(string bright, string deep)
        {
            var rgb = Color.Parse(bright);
            var contrast = Color.Parse(deep);
            static IImmutableBrush Tint(Color c, byte a) => new ImmutableSolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B));
            Body = Tint(rgb, 255);
            Glow = Tint(rgb, 60);
            Halo = new ImmutablePen(Glow, 7);
            Pulse = new ImmutablePen(Body, 1.6);
            for (int i = 0; i < Rings.Length; i++)
                Rings[i] = new ImmutablePen(Tint(rgb, (byte)(220 - 44 * i)), 1.3);
            for (int i = 0; i < Ribbon.Length; i++)
                Ribbon[i] = new ImmutablePen(Tint(rgb, (byte)(38 + i * 31)), 1.5 + i * .25);
            Dark = [new Pen(Tint(rgb, 112), 1.2), new Pen(Tint(rgb, 68), 1.1), new Pen(Tint(rgb, 41), 1), Pulse];
            Light = [new Pen(Tint(contrast, 156), 1.2), new Pen(Tint(contrast, 106), 1.1),
                     new Pen(Tint(contrast, 69), 1), new Pen(Tint(contrast, 255), 1.6)];
        }
    }

    private static readonly Ink MessageInk = new("#40DCF9", "#006D8D");
    private static readonly Ink AdvertInk = new("#FFBD45", "#995400");
    private static readonly Ink AckInk = new("#87F071", "#166828");
    private static readonly Ink TraceInk = new("#C193FF", "#6731AA");
    private static readonly Ink OtherInk = new("#FF7C92", "#AA1946");
    private static Ink ForKind(string kind) => kind switch
    {
        "Text" => MessageInk,
        "Advert" => AdvertInk,
        "ACK" => AckInk,
        "Trace" => TraceInk,
        _ => OtherInk
    };

    internal static IBrush PacketColour(string kind) => ForKind(kind).Body;

    private static readonly IPen Pulse = new Pen(Amber, 1.5);

    private void DrawHistory(DrawingContext context)
    {
        if (!_running) return;
        // Keep the native map's provider attribution readable.
        using var clip = context.PushClip(new Rect(0, 0, Bounds.Width, Math.Max(0, Bounds.Height - (Bounds.Width < 340 ? 29 : 16))));
        context.FillRectangle(Sky, new Rect(Bounds.Size));
        if (ShowNight) DrawNight(context);
        foreach (var (from, to, pen) in _links)
            context.DrawLine(pen, from, to);
        if (_focusPoint is { } focus) context.DrawEllipse(Glow, Pulse, focus, 9, 9);
        foreach (var (point, observer) in _points)
        {
            double r = observer ? 2.9 : 2.1;
            context.DrawEllipse(observer ? Observer : Node, Outline, point, r, r);
        }
    }

    private static Point Arc(Point a, Point b, double fraction)
    {
        var delta = b - a;
        double distance = Math.Max(1, Math.Sqrt(delta.X * delta.X + delta.Y * delta.Y));
        double bend = Math.Min(19, distance * .12) * 4 * fraction * (1 - fraction) / distance;
        return new(a.X + delta.X * fraction + delta.Y * bend, a.Y + delta.Y * fraction - delta.X * bend);
    }

    private bool CompactMotion => !_monitor && !Wallpaper;

    private void DrawMotion(DrawingContext context)
    {
        using var clip = context.PushClip(new Rect(0, 0, Bounds.Width, Math.Max(0, Bounds.Height - (Bounds.Width < 340 ? 29 : 16))));
        long now = Environment.TickCount64;
        int life = TrailLife;
        const int flight = CartoTrailQueue.FlightMs;
        if (_trails.Active.Count == 0) return;
        bool compact = CompactMotion;
        foreach (var trail in _trails.Active)
        {
            long elapsed = now - trail.Start;
            if (elapsed < 0 || elapsed >= life) continue;
            double t = elapsed <= flight ? (double)elapsed / flight :
                1 + .91 * (elapsed - flight) / (life - flight);
            // Reproject active hops so trails stay attached to their stations during a drag.
            var hop = trail.Hop;
            var a = Project(hop.From);
            var b = hop.From == hop.To ? a : Project(hop.To);
            if (compact) DrawCompact(context, a, b, t, ForKind(hop.Link.Kind), trail.Parent > 0);
            else DrawTrail(context, a, b, t, hop.Link.Kind, trail.Parent > 0);
        }
    }

    // A small map needs only three strokes to show the direction of travel.
    // Reuse tinted pens instead of a group-opacity layer for every hop and
    // expanding ring. Leave full-size trails and single-packet playback alone.
    private static void DrawCompact(DrawingContext context, Point a, Point b, double t, Ink ink, bool continuation)
    {
        double head = Math.Min(1, t), tail = Math.Max(0, t - .84);
        var tip = Arc(a, b, head);
        if (a != b && tail < head)
        {
            var start = Arc(a, b, tail);
            for (int i = 1; i <= 3; i++)
            {
                var end = i == 3 ? tip : Arc(a, b, tail + (head - tail) * i / 3);
                context.DrawLine(ink.Ribbon[i * 3 - 2], start, end);
                start = end;
            }
        }
        double fade = Math.Clamp((1.91 - t) * 2.3, 0, 1);
        double size = 3.6 * fade;
        context.DrawEllipse(ink.Glow, null, tip, size * 2, size * 2);
        context.DrawEllipse(ink.Body, null, tip, size, size);
        if (fade > .5) context.DrawEllipse(Head, null, tip, 1.6, 1.6);
        bool departing = a != b && t < 1;
        double wave = a == b ? t / 1.5 : departing ? t / .7 : (t - 1) / .55;
        if ((!continuation || !departing) && wave is >= 0 and < 1)
        {
            double r = 4 + 14 * wave;
            context.DrawEllipse(null, ink.Rings[(int)(wave * ink.Rings.Length)], departing ? a : b, r, r);
        }
    }

    // Single-message replay uses the same palette and renderer, with its own playhead.
    internal static void DrawTrail(DrawingContext context, Point a, Point b, double t,
        string kind = "Text", bool continuation = false)
    {
        var ink = ForKind(kind);
        using var fade = context.PushOpacity(Math.Clamp((1.91 - t) * 2.3, 0, 1));
        double fraction = Math.Min(1, t), tail = Math.Max(0, t - .84);
        var tip = Arc(a, b, fraction);
        if (a != b && tail < fraction)
        {
            var previous = Arc(a, b, tail);
            for (int i = 0; i < ink.Ribbon.Length; i++)
            {
                var next = Arc(a, b, tail + (fraction - tail) * (i + 1) / ink.Ribbon.Length);
                context.DrawLine(ink.Halo, previous, next);
                context.DrawLine(ink.Ribbon[i], previous, next);
                previous = next;
            }
        }
        context.DrawEllipse(ink.Glow, null, tip, 8, 8);
        context.DrawEllipse(ink.Body, Outline, tip, 4.5, 4.5);
        context.DrawEllipse(Head, null, tip, 2.2, 2.2);
        // A relay emits one arrival ring even when several branches depart.
        bool departure = a != b && t < 1;
        var wave = a == b ? t / 1.5 : departure ? t / .7 : (t - 1) / .55;
        if ((!continuation || !departure) && wave is >= 0 and <= 1)
        {
            using var alpha = context.PushOpacity(1 - wave);
            var radius = 4 + 19 * wave;
            context.DrawEllipse(null, ink.Pulse, departure ? a : b, radius, radius);
        }
    }
}
