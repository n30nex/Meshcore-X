using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using static MC1.Windows.Services.CartoFeed;

namespace MC1.Windows.Controls;

public sealed partial class CartoSurface
{
    private bool _monitor;
    private (string Caption, string Status, int Links)? _lastSummary;
    private CartoMiniViewport? _visit;
    internal CartoMiniViewport CurrentView => new(CenterLatitude, CenterLongitude, Zoom - _fitZoom);

    // A temporary favourite must never overwrite the home view or change Beacon.
    internal void Visit(CartoMiniViewport view)
    {
        if (view is not { Latitude: >= -85 and <= 85, Longitude: >= -180 and <= 180, ZoomOffset: >= -18 and <= 18 }) return;
        _visit = view;
        CameraChanged();
        if (ReplayHours > 0) Playback(ReplayHours);
    }

    private void MoveView(CartoMiniViewport view)
    {
        if (_visit == null) _owner!.MoveMini(view);
        else
        {
            _visit = view;
            CameraChanged();
        }
    }

    private CartoRadio? _radio;
    private string? _radioId;
    private readonly Network _empty = new();
    private CancellationTokenSource? _load, _capture;
    private bool _resume;
    private bool _awaitingNetwork;
    private readonly List<RxLogRecord> _waiting = [];
    private Network World => Follow ? _radio?.World ?? _empty : CartoFeed.Current;
    private Link[] _recording = [];
    private long _start, _end, _lastStep;
    private int _cursor;
    private string? _focus;
    private Point? _focusPoint;
    private readonly Dictionary<(string, string), (int Index, long Heard)> _pairs = [];
    private readonly HashSet<string> _lit = [];
    private string? _loadError;
    private string? _kind, _channel;
    private long Clock => ReplayHours == 0 ? World.Now : _start + (long)((_end - _start) * Position);
    internal bool Follow { get; private set; }
    internal bool Playing { get; private set; }
    internal int ReplayHours { get; private set; }
    internal double Position { get; private set; }
    internal int Persistence { get; set; } = 2;
    internal bool ShowNight { get; private set; }
    internal string? Selection => _focus != null && World.Nodes.TryGetValue(_focus, out var node) ? node.Name : null;
    internal string? SelectedChannel => _channel;
    internal int ReplayCount => _recording.Length;
    internal bool HasFilters => _focus != null || _kind != null || _channel != null;
    internal event Action? MonitorChanged;
    internal IEnumerable<string> ChannelNames => _radio == null ? [] : _radio.Channels.Order(StringComparer.OrdinalIgnoreCase);

    internal string Caption
    {
        get
        {
            if (_loadError != null) return _loadError;
            if (Follow && _radioId == null) return "Select a radio first";
            if (Follow && _radio == null) return "Loading receptions…";
            if (ReplayHours > 0)
            {
                if (_capture != null || _awaitingNetwork) return "Preparing playback…";
                if (_recording.Length == 0) return "No mapped observations here";
                var local = DateTimeOffset.FromUnixTimeMilliseconds(Clock).LocalDateTime;
                return $"{local:ddd HH:mm} · {(Follow ? "Radio RX" : "Last heard")} · {_cursor}/{_recording.Length}";
            }
            if (Follow && !AppHost.Core.Settings.Current.RxLogEnabled) return "Radio RX · logging off";
            if (Follow && _radio?.Count == 0) return "No RX history";
            return Selection ?? _channel ?? _kind ?? (Follow ? $"My radio · {_radio?.Count} RX" : "Regional activity");
        }
    }

    internal void EnableMonitor()
    {
        _monitor = true;
        if (_running && !Follow) CartoFeed.SetHistory(Changed, true);
        var prefs = AppHost.Core.Settings.Current;
        Persistence = Math.Clamp(prefs.CartoTrailSeconds, 1, 8);
        ShowNight = prefs.CartoNight;
        RefreshHistory();
    }

    internal void Night(bool show)
    {
        ShowNight = show;
        if (_running) _history.InvalidateVisual();
    }

    internal void FocusRelay(Point at)
    {
        if (!_monitor || !_running) return;
        double radius = 16;
        string? selected = null;
        foreach (var (id, point) in _projected)
        {
            var distance = Point.Distance(point, at);
            if (distance > radius || !World.Nodes.TryGetValue(id, out var node) || !node.Relay ||
                ((Follow || HasFilters || ReplayHours != 0) && !_lit.Contains(id))) continue;
            radius = distance;
            selected = id;
        }
        if (selected == _focus) selected = null;
        if (selected == _focus) return;
        _focus = selected;
        Refilter();
    }

    internal void Filter(string? kind, string? channel, bool clearFocus = false)
    {
        _kind = kind;
        _channel = Follow ? channel : null;
        if (clearFocus) _focus = null;
        Refilter();
    }

    private void Refilter()
    {
        ResetPacketAge();
        if (_running) UpdateStatus();
        ClearTrails();
        if (ReplayHours != 0) Capture(Playing || _resume);
        RefreshHistory();
        MonitorChanged?.Invoke();
    }

    private bool Matches(Link link) =>
        (_focus == null || link.From == _focus || link.To == _focus) &&
        (_kind == null || _kind == link.Kind) &&
        (_channel == null || string.Equals(_channel, link.Channel, StringComparison.OrdinalIgnoreCase));

    internal void SelectSource(bool local)
    {
        if (Follow == local) return;
        Stop();
        Follow = local;
        _focus = _channel = null;
        _loadError = null;
        UpdateActivity();
        MonitorChanged?.Invoke();
    }

    private void StartSource()
    {
        if (Follow)
        {
            AppHost.Core.RxLog.EntryAdded += Received;
            _ = LoadRadioAsync();
        }
        else CartoFeed.Subscribe(Changed, _monitor || Hours > 0);
    }

    private void StopSource()
    {
        if (Follow) AppHost.Core.RxLog.EntryAdded -= Received;
        else CartoFeed.Unsubscribe(Changed);
        _load?.Cancel();
        _load = null;
        CancelCapture();
        _waiting.Clear();
        _radio = null;
        _radioId = null;
        _lastSummary = null;
        _recording = [];
        _cursor = ReplayHours = 0;
        Playing = false;
        _focusPoint = null;
        _lit.Clear();
        _pairs.Clear();
    }

    private void Received(RxLogRecord row)
    {
        var record = CartoRadio.RouteOnly(row);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_running || !Follow || record.RadioId != _radioId || record.RadioId != AppHost.Core.RadioId) return;
            if (!HasFilters) NotePacket(record.ReceivedAt);
            if (_radio == null)
            {
                if (_load != null && _waiting.Count < 512) _waiting.Add(record);
                return;
            }
            int channels = _radio.Channels.Count;
            int links = _radio.World.Links.Count;
            var hops = _radio.Add(record, true);
            if (HasFilters && hops.Any(h => Matches(h.Link))) NotePacket(record.ReceivedAt);
            // Unmapped packets still count as RX. Redraw only if the route
            // layer gained observations or an old entry was evicted.
            if (ReplayHours == 0 && (hops.Length != 0 || links != _radio.World.Links.Count)) Changed(hops);
            if (channels != _radio.Channels.Count) MonitorChanged?.Invoke();
        }, DispatcherPriority.Background);
    }

    private async Task LoadRadioAsync()
    {
        _load?.Cancel();
        _load = null;
        _radio = null;
        _loadError = null;
        _waiting.Clear();
        if (_radioId != AppHost.Core.RadioId) _focus = _channel = null;
        ResetPacketAge();
        var id = _radioId = AppHost.Core.RadioId;
        Playback(0);
        if (id == null) return;
        using var source = _load = new CancellationTokenSource();
        try
        {
            var app = AppHost.Core;
            var map = await Task.Run(() => CartoRadio.Load(app, id, source.Token), source.Token);
            if (_load != source || id != app.RadioId) return;
            foreach (var row in _waiting) map.Add(row, false);
            _radio = map;
            if (!HasFilters) NotePacket(map.LastHeard);
            if (ReplayHours != 0) Capture(_resume);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or System.Data.Common.DbException or ObjectDisposedException)
        {
            if (_load == source) _loadError = "RX history unavailable";
        }
        finally
        {
            if (_load == source)
            {
                _load = null;
                _waiting.Clear();
                UpdateStatus();
                RefreshHistory();
                MonitorChanged?.Invoke();
            }
        }
    }

    internal void Playback(int hours)
    {
        if (hours is not (0 or 1 or 24 or 168)) return;
        if (hours == 168 && !Follow) SelectSource(true);
        ReplayHours = hours;
        Position = 0;
        _cursor = 0;
        _recording = [];
        ClearTrails();
        Playing = false;
        if (hours > 0) Capture(_animate);
        else CancelCapture();
        _lastStep = Environment.TickCount64;
        Schedule();
        if (_running) UpdateStatus();
        RefreshHistory();
        MonitorChanged?.Invoke();
    }

    private void CancelCapture()
    {
        _capture?.Cancel();
        _capture = null;
        _awaitingNetwork = _resume = false;
    }

    private void Capture(bool resume)
    {
        CancelCapture();
        _resume = resume;
        _recording = [];
        _cursor = 0;
        Playing = false;
        var world = World;
        _end = world.Now;
        _start = _end - ReplayHours * 3600000L;
        if (!_running || (Follow && _radio == null)) return;
        if (!Follow && !world.Ready && world.Links.Count == 0)
        {
            _awaitingNetwork = true;
            return;
        }
        // Do not project every observation. Snapshot visible station IDs and copy
        // the UI-owned link collection once, then filter and order off the dispatcher.
        var (north, south, west, east) = _map.VisibleBounds();
        HashSet<string> visible = [];
        foreach (var (id, node) in world.Nodes)
            if (node.Lat >= south && node.Lat <= north && node.Lon >= west && node.Lon <= east)
                visible.Add(id);
        _ = PrepareAsync(world.Links.Values.ToArray(), visible, _start, _end, _focus, _kind, _channel);
    }

    internal static Link[] InWindow(Link[] snapshot, HashSet<string> visible, long start, long end,
        string? focus, string? kind, string? channel, CancellationToken token)
    {
        List<Link> matching = [];
        foreach (var link in snapshot)
        {
            token.ThrowIfCancellationRequested();
            if (link.Heard < start || link.Heard > end ||
                (focus != null && focus != link.From && focus != link.To) ||
                (kind != null && kind != link.Kind) ||
                (channel != null && !string.Equals(channel, link.Channel, StringComparison.OrdinalIgnoreCase)) ||
                (!visible.Contains(link.From) && !visible.Contains(link.To))) continue;
            matching.Add(link);
        }
        token.ThrowIfCancellationRequested();
        return matching.OrderBy(x => x.Heard).ToArray();
    }

    private async Task PrepareAsync(Link[] snapshot, HashSet<string> visible, long start, long end,
        string? focus, string? kind, string? channel)
    {
        using var operation = _capture = new CancellationTokenSource();
        try
        {
            var entries = await Task.Run(() => InWindow(snapshot, visible, start, end,
                focus, kind, channel, operation.Token), operation.Token);
            if (_capture != operation) return;
            _recording = entries;
            _cursor = After(entries, Clock);
            Playing = _resume && entries.Length > 0 && Position < 1;
            _lastStep = Environment.TickCount64;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            if (_capture == operation)
            {
                _capture = null;
                _resume = false;
                Schedule();
                RefreshHistory();
                MonitorChanged?.Invoke();
            }
        }
    }

    internal static int After(Link[] entries, long time)
    {
        int left = 0, right = entries.Length;
        while (left < right)
        {
            int mid = left + (right - left) / 2;
            if (entries[mid].Heard <= time) left = mid + 1;
            else right = mid;
        }
        return left;
    }

    internal void PlayPause()
    {
        if (ReplayHours == 0 || _recording.Length == 0) return;
        if (Position >= 1) Seek(0);
        Playing = !Playing;
        _lastStep = Environment.TickCount64;
        Schedule();
        MonitorChanged?.Invoke();
    }

    internal void Seek(double position)
    {
        if (ReplayHours == 0 || !double.IsFinite(position)) return;
        Playing = false;
        Position = Math.Clamp(position, 0, 1);
        ClearTrails();
        _resume = false;
        _cursor = After(_recording, Clock);
        _dirty = true;
        if (Environment.TickCount64 - _refresh >= 75) RefreshHistory();
        Schedule();
        MonitorChanged?.Invoke();
    }

    private void Advance(long now)
    {
        if (!Playing || now - _lastStep < 120) return;
        Position = Math.Min(1, Position + (now - _lastStep) / 45000d);
        _lastStep = now;
        long clock = Clock;
        int last = _cursor;
        while (_cursor < _recording.Length && _recording[_cursor].Heard <= clock) _cursor++;
        if (last != _cursor)
        {
            _dirty = true;
            if (_animate)
            {
                CartoTrailQueue.Trail? previous = null;
                for (int i = Math.Max(last, _cursor - 16); i < _cursor; i++)
                {
                    var link = _recording[i];
                    if (World.Nodes.TryGetValue(link.From, out var a) && World.Nodes.TryGetValue(link.To, out var b))
                    {
                        // Regional history only retains the latest observation per
                        // link. Do not reconstruct packet paths from those snapshots.
                        if (!Follow) previous = null;
                        _trails.Append(new(a, b, link), now, Follow, ref previous);
                    }
                }
                _trails.Trim(48);
            }
        }
        if (Position >= 1)
        {
            Playing = false;
            RefreshHistory();
        }
        Schedule();
        MonitorChanged?.Invoke();
    }

    private static readonly IBrush NightTint = Brush.Parse("#62122452");
    private static readonly IPen Terminator = new Pen(Brush.Parse("#B7FFD79D"), 1.5);

    // Approximate solar declination and equation of time. Longitude wraps naturally.
    internal static (double Declination, double Noon) Sun(DateTimeOffset utc)
    {
        utc = utc.ToUniversalTime();
        double d = 2 * Math.PI / 365.2422 * (utc.DayOfYear - 1 + utc.TimeOfDay.TotalDays - .5);
        double eq = 229.18 * (.000075 + .001868 * Math.Cos(d) - .032077 * Math.Sin(d)
            - .014615 * Math.Cos(2*d) - .040849 * Math.Sin(2*d));
        double declination = .006918 - .399912 * Math.Cos(d) + .070257 * Math.Sin(d)
            - .006758 * Math.Cos(2*d) + .000907 * Math.Sin(2*d)
            - .002697 * Math.Cos(3*d) + .00148 * Math.Sin(3*d);
        return (declination, 180 - (utc.TimeOfDay.TotalMinutes + eq) / 4);
    }

    private void DrawNight(DrawingContext context)
    {
        var (dec, noon) = Sun(DateTimeOffset.FromUnixTimeMilliseconds(Clock));
        var width = Bounds.Width;
        var baseY = dec > 0 ? Bounds.Height : 0;
        var shade = new StreamGeometry();
        using (var path = shade.Open())
        {
            path.BeginFigure(new Point(0, baseY), true);
            int steps = Math.Clamp((int)Math.Ceiling(width / 5), 2, 900);
            for (int i = 0; i <= steps; i++)
            {
                var x = width * i / steps;
                var (_, lon) = _map.FromScreen(new Point(x, 0));
                var cosine = Math.Cos((lon - noon) * Math.PI / 180);
                double lat = Math.Atan(-cosine / Math.Tan(dec)) * 180 / Math.PI;
                var y = _map.ToScreen(Math.Clamp(lat, -85.05, 85.05), lon).Y;
                path.LineTo(new Point(x, Math.Clamp(y, -3, Bounds.Height + 3)));
            }
            path.LineTo(new Point(width, baseY));
            path.EndFigure(true);
        }
        context.DrawGeometry(NightTint, Terminator, shade);
    }
}
