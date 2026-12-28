using Avalonia.Threading;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

public sealed record MapRoute(PropagationRoute Route)
{
    public string Name { get; } = string.Join(" → ", Route.Points.SkipLast(1)
        .Select(p => p.Name == "Unknown relay" ? p.Hash : p.Name));
    public string Clock => Route.HeardAt.LocalDateTime.ToString("HH:mm:ss");
    public string Label => $"{Clock}  ·  {Name}";
    public string Detail => $"{Label}  ·  {Route.Receiver}";

    // Flood paths can have holes. A straight line across an unresolved hop invents a link.
    public IEnumerable<MapPolyline> Segments(string color, bool dashed = false, double thickness = 3)
    {
        for (int i = 1; i < Route.Points.Count; i++)
        {
            var a = Route.Points[i - 1];
            var b = Route.Points[i];
            if (a.ConnectsTo(b) && a.Location != b.Location)
                yield return new MapPolyline
                {
                    Points = [a.Location, b.Location], Color = color, Dashed = dashed, Thickness = thickness
                };
        }
    }
}

internal sealed record MapSnapshot(string Radio, MapActivityReport Activity, IReadOnlyList<MapRoute> Routes,
    (long Rx, long Tx) Messages)
{
    public MC1.Core.Data.NetworkPulse Pulse { get; init; }
    public long LiveStart => Activity.A.Window.EndMs - 15 * 60_000;
    public IEnumerable<MapRoute> LiveRoutes => Routes.Where(r => r.Route.HeardAt.ToUnixTimeMilliseconds() >= LiveStart);
    public IEnumerable<ActivityRow> LiveStations =>
        Activity.Rows.Where(r => r.Station.Located && r.A!.LastMs >= LiveStart);
}

/// <summary>One active view at a time. Coalesce bursts, age the windows on quiet networks,
/// and discard the old snapshot immediately on a radio switch.</summary>
internal sealed class MapActivityFeed(bool messages, Action<MapSnapshot?, string> update)
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(10) };
    private CancellationTokenSource? _reading;
    private string? _radio;
    private int _dirty;
    private int _radioRefreshQueued;
    private int _ticks;
    private MeshApp Core => AppHost.Core;

    private TimeSpan? _relayWindow;

    public void SetRelayWindow(TimeSpan? interval)
    {
        if (_relayWindow == interval) return;
        _relayWindow = interval;
        if (!_clock.IsEnabled) return;
        _reading?.Cancel();
        _reading = null;
        Refresh();
    }

    public void Start()
    {
        if (_clock.IsEnabled) return;
        _clock.Tick += Tick;
        _clock.Start();
        Core.DataChanged += Changed;
        _radio = Core.RadioId;
        Refresh();
    }

    public void Stop()
    {
        _clock.Stop();
        _clock.Tick -= Tick;
        Core.DataChanged -= Changed;
        _reading?.Cancel();
        _reading = null;
        _radio = null;
    }

    private void Changed(DataChange change)
    {
        if (change.Kind is not (DataKind.Radio or DataKind.Contacts or DataKind.Discovered or DataKind.RxLog) &&
            !(messages && change.Kind is DataKind.Messages or DataKind.RoomMessages or DataKind.Conversations)) return;
        // RX packets can arrive in bursts on a worker thread. Regular traffic
        // only needs to mark the next tick dirty, without waking the UI.
        Interlocked.Exchange(ref _dirty, 1);
        if (Volatile.Read(ref _radio) == Core.RadioId || Interlocked.Exchange(ref _radioRefreshQueued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _radioRefreshQueued, 0);
            if (_clock.IsEnabled && _radio != Core.RadioId) Refresh();
        });
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (Volatile.Read(ref _dirty) != 0 || ++_ticks >= 6) Refresh();
    }

    private void Refresh()
    {
        if (!_clock.IsEnabled) return;
        if (_radio != Core.RadioId)
        {
            _reading?.Cancel();
            _reading = null;
            _radio = Core.RadioId;
            update(null, "Loading local history…");
        }
        if (_reading != null) return;
        _ticks = 0;
        Interlocked.Exchange(ref _dirty, 0);
        if (_radio is null)
        {
            update(null, "Select a saved radio to see local activity.");
            return;
        }
        _reading = new CancellationTokenSource();
        _ = ReadAsync(_radio, _reading);
    }

    private async Task ReadAsync(string radio, CancellationTokenSource source)
    {
        try
        {
            var core = Core;
            var window = ActivityWindow.EndingAt(Time.Now(), TimeSpan.FromDays(1));
            ActivityWindow? relayWindow = _relayWindow is { } interval
                ? ActivityWindow.EndingAt(window.EndMs - 1, interval) : null;
            var lookup = core.Contacts.LookupPath();
            (double Lat, double Lon)? self = core.SelfInfo is { } s ? (s.Latitude, s.Longitude) : null;
            var data = await Task.Run(() =>
            {
                var report = MapActivity.Read(core.Db, radio, window, cancellation: source.Token, includeLinks: false, relayWindow: relayWindow);
                source.Token.ThrowIfCancellationRequested();
                var routes = MapLabTools.FromLog(core.Db.GetRecentFloodPaths(radio, window), lookup, self)
                    .Select(r => new MapRoute(r)).ToArray();
                source.Token.ThrowIfCancellationRequested();
                return new MapSnapshot(radio, report, routes, messages ? core.Db.GetMessageActivity(radio, window) : default)
                {
                    Pulse = messages ? core.Db.ReadPulse(radio, report) : default
                };
            }, source.Token);
            if (!source.IsCancellationRequested && Core.RadioId == radio) update(data, "");
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (source.IsCancellationRequested || Core.RadioId != radio) return;
            Core.Log.Warn("Activity", ex.Message);
            update(null, "Could not read local history. The app will retry.");
        }
        finally
        {
            if (_reading == source) _reading = null;
            source.Dispose();
        }
    }
}
