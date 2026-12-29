using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record ExplorerRow(string Title, string Detail, string Tag, string? Key = null,
    ExplorerRoute? Path = null, ExplorerLink? Link = null);

/// <summary>One radio, one time window. Never polls the radio or requests a remote login.</summary>
public sealed partial class NetworkExplorerViewModel : ToolPage
{
    private NetworkReport? _report;
    private string? _radio, _focus;
    private CancellationTokenSource? _pending;
    private readonly List<ExplorerRow> _trail = [];
    private readonly Debouncer _filter;
    private bool _disposed;
    private string _section = "Stations";
    private double _width = 320, _height = 190;

    [ObservableProperty] private IReadOnlyList<ExplorerRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<MapMarker> _markers = [];
    [ObservableProperty] private IReadOnlyList<MapPolyline> _lines = [];
    [ObservableProperty] private IReadOnlyList<(double, double, int)> _heat = [];
    [ObservableProperty] private MapMarker? _picked;
    [ObservableProperty] private double _latitude = 52;
    [ObservableProperty] private double _longitude = -98;
    [ObservableProperty] private double _zoom = 3;
    [ObservableProperty] private int _period;
    [ObservableProperty] private bool _trackedOnly;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _canGoBack;
    [ObservableProperty] private bool _showMap;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _heading = "Network explorer";
    [ObservableProperty] private string _caption = "";
    [ObservableProperty] private string _empty = "";
    [ObservableProperty] private string _snapshot = "";

    public bool Stations => _section == "Stations";
    public bool Health => _section == "Health";
    public bool Routes => _section == "Routes";
    public bool Coverage => _section == "Coverage";
    public bool ShowTrackedFilter => Health && !CanGoBack;
    public bool CanSurvey => Coverage && !CanGoBack && _report != null;
    public bool Metric => Core.Settings.Current.UseMetricUnits;
    public IReadOnlyList<string> Periods { get; } = ["24 hours", "7 days", "30 days", "Prior 24 h", "Prior 7 d", "Prior 30 d"];

    public NetworkExplorerViewModel()
    {
        _filter = new Debouncer(TimeSpan.FromMilliseconds(150), () =>
        {
            if (!_disposed && _report != null && !CanGoBack) Render();
        });
        OnStatus(() => Ui(CheckRadio));
        OnData(change =>
        {
            if (change.Kind is DataKind.Radio) Ui(CheckRadio);
        });
        Track(() =>
        {
            _disposed = true;
            _pending?.Cancel();
        });
    }

    private void CheckRadio()
    {
        if (_disposed || _radio == Core.RadioId) return;
        var visible = AppHost.Main?.CurrentPage is ToolsViewModel tools && tools.Current == this;
        if (_radio == null && !visible) return;
        Reset();
        if (visible) OnShown();
    }

    private void Reset()
    {
        _pending?.Cancel();
        _report = null;
        _radio = null;
        _focus = null;
        _trail.Clear();
        Search = "";
        TrackedOnly = false;
        Render();
    }

    public override void OnShown() => _ = Refresh();

    [RelayCommand]
    private async Task Refresh()
    {
        if (_disposed) return;
        if (_radio != Core.RadioId) Reset();
        if (Core.RadioId is not { } radio || Core.Messages.ScreenLocked)
        {
            Reset();
            return;
        }
        _radio = radio;
        _pending?.Cancel();
        using var work = new CancellationTokenSource();
        _pending = work;
        Busy = true;
        var days = (Period % 3) switch { 1 => 7, 2 => 30, _ => 1 };
        var length = TimeSpan.FromDays(days);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var window = ActivityWindow.EndingAt(now - (Period >= 3 ? (long)length.TotalMilliseconds : 0), length);
        var watch = Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(radio)?.PublicKeyHex;
        var db = Core.Db;
        try
        {
            var report = await Task.Run(() => NetworkExplorer.Build(db, radio, window, watch, work.Token), work.Token);
            if (work.IsCancellationRequested || radio != Core.RadioId || _disposed) return;
            if (Core.Messages.ScreenLocked) { Reset(); return; }
            _report = report;
            // Re-resolve a selected station after a refresh. A previous route is a snapshot.
            _focus ??= _trail.LastOrDefault()?.Key;
            _trail.Clear();
            ResolveFocus();
            Render();
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (work.IsCancellationRequested || _disposed) return;
            Core.Log.Warn("Network explorer", ex.GetType().Name);
            _report = null;
            _trail.Clear();
            Render();
            Empty = "Could not read this radio’s history. Try Refresh.";
        }
        finally
        {
            if (_pending == work)
            {
                _pending = null;
                Busy = false;
            }
        }
    }

    partial void OnPeriodChanged(int value)
    {
        if (value < 0 || _disposed) return;
        _report = null;
        _focus = _trail.LastOrDefault()?.Key;
        _trail.Clear();
        Render();
        OnShown();
    }

    partial void OnSearchChanged(string value)
    {
        if (_report != null && !CanGoBack) _filter.Trigger();
    }

    partial void OnTrackedOnlyChanged(bool value)
    {
        if (_report != null) Render();
    }

    partial void OnPickedChanged(MapMarker? value)
    {
        if (value?.Tag is not string key || _report == null || !_report.Stations.TryGetValue(key, out var node)) return;
        Open(new(node.Station.Name, "", "", key));
    }

    [RelayCommand]
    public void OpenSection(string section)
    {
        if (section is not ("Stations" or "Coverage" or "Health" or "Routes")) return;
        _section = section;
        _focus = null;
        _trail.Clear();
        Search = "";
        OnPropertyChanged(nameof(Stations));
        OnPropertyChanged(nameof(Health));
        OnPropertyChanged(nameof(Coverage));
        OnPropertyChanged(nameof(Routes));
        Render();
    }

    public void FocusStation(string keyOrName)
    {
        if (string.IsNullOrWhiteSpace(keyOrName)) return;
        OpenSection("Stations");
        if (_report == null && !Busy) OnShown();
        _focus = keyOrName.Trim();
        if (_report != null) { ResolveFocus(); Render(); }
    }

    private void ResolveFocus()
    {
        if (_focus is not { } query || _report == null) return;
        _focus = null;
        var found = _report.Stations.Values.Where(n => query.Length >= 8 &&
            n.Station.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (found.Length == 0)
            found = _report.Stations.Values.Where(n => n.Station.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
                .Take(2).ToArray();
        if (found.Length == 1)
            _trail.Add(new(found[0].Station.Name, "", "", found[0].Station.Key));
        else Search = query;
    }

    [RelayCommand]
    private void Open(ExplorerRow row)
    {
        if (_report == null || Core.RadioId != _radio || Core.Messages.ScreenLocked) return;
        if (row.Key != null && !_report.Stations.ContainsKey(row.Key)) return;
        if (row.Path != null && !_report.Routes.Contains(row.Path)) return;
        if (row.Link != null && !_report.Links.Contains(row.Link)) return;
        if (row.Key != null && _trail.LastOrDefault()?.Key == row.Key) return;
        if (_trail.Count == 12) _trail.RemoveAt(0);
        _trail.Add(row);
        Render();
    }

    public bool TryBack()
    {
        if (_trail.Count == 0) return false;
        _trail.RemoveAt(_trail.Count - 1);
        Render();
        return true;
    }

    [RelayCommand] private void Back() => TryBack();

    [RelayCommand]
    private void FieldSurvey()
    {
        if (!CanSurvey || AppHost.Main is not { } main || _radio != Core.RadioId || Core.Messages.ScreenLocked) return;
        main.Navigate(Page.Map);
        main.Map.SelectPresetCommand.Execute(MapPreset.Coverage);
        main.Map.CoverageMode = 2;
    }

    internal void Resize(double width, double height)
    {
        if (width <= 1 || height <= 1) return;
        (_width, _height) = (width, height);
        Fit();
    }

    [RelayCommand]
    private void Fit()
    {
        if (Markers.Count == 0) return;
        var n = Markers.Max(m => m.Latitude);
        var s = Markers.Min(m => m.Latitude);
        var w = Markers.Min(m => m.Longitude);
        var e = Markers.Max(m => m.Longitude);
        var a = MapMath.ToPixel(n, w, 0);
        var b = MapMath.ToPixel(s, e, 0);
        (Latitude, Longitude) = MapMath.FromPixel((a.X + b.X) / 2, (a.Y + b.Y) / 2, 0);
        Zoom = Math.Min(13, MapMath.FitZoom(n, s, w, e, _width, _height, 36));
    }

    private static string Short(ActivityStation station) => station.Key[..8];
    private static string CountLabel(int number, string noun) =>
        $"{number:N0} {noun}{(number == 1 ? "" : "s")}";

    private static string Label(ActivityStation station) =>
        string.IsNullOrWhiteSpace(station.Name) ? Short(station) : station.Name;
    private static string Stamp(long at) => DateTimeOffset.FromUnixTimeMilliseconds(at).LocalDateTime.ToString("MMM d, HH:mm");
    private static string Ago(long at) => at > 0 ? Formatters.AgoMs(at) : "No records";
    private static string Role(ExplorerStation node) =>
        node.Watched ? "Watching" : node.Favourite ? "Favourite" : node.Station.IsRepeater ? "Repeater" : "Station";

    private static string Signal(ExplorerStation node)
    {
        if (node.Signal is not double signal) return "";
        var trend = node.ChangeDb is double delta ? $" ({delta:+0.#;-0.#;0})" : "";
        return $" · SNR {signal:0.#} dB{trend}";
    }

    private static string Readings(ExplorerStation node)
    {
        var battery = node.LastMv is long mv ? $"{mv / 1000d:0.000} V" : "";
        if (node.FirstBatteryAt < node.BatteryAt && node.FirstMv is long first && node.LastMv is long last)
            battery += $" ({last - first:+0;-0;0} mV)";
        if (node.BatteryAt > 0) battery += " · " + Stamp(node.BatteryAt);
        var uptime = node.Uptime is long seconds ? $"Up {Formatters.Duration(seconds)} · {Stamp(node.UptimeAt)}" : "";
        return string.Join("\n", new[] { battery, uptime }.Where(t => t.Length > 0));
    }

    private static ExplorerRow StationRow(ExplorerStation node, string? tag = null, bool includeReadings = false)
    {
        var last = node.LastHeard > 0 ? Ago(node.LastHeard) : "No RX";
        var detail = $"{Short(node.Station)} · {last}{Signal(node)}";
        if (includeReadings && Readings(node) is { Length: > 0 } power) detail += "\n" + power;
        return new(Label(node.Station), detail, tag ?? Role(node), node.Station.Key);
    }

    private static ExplorerRow RouteRow(ExplorerRoute route, string? tag = null) =>
        new(string.Join(" → ", route.Hops.Select(Label)),
            $"{route.Receptions:N0} RX · {Ago(route.LastHeard)}" +
            (route.AlternativeGroups > 0 ? $" · {route.AlternativeGroups:N0} with alternatives" : ""),
            tag ?? "Path", Path: route);

    private bool Matches(ActivityStation station) =>
        string.IsNullOrWhiteSpace(Search) || Label(station).Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) ||
        station.Key.StartsWith(Search.Trim(), StringComparison.OrdinalIgnoreCase);

    private void Render()
    {
        Picked = null;
        CanGoBack = _trail.Count != 0;
        OnPropertyChanged(nameof(ShowTrackedFilter));
        OnPropertyChanged(nameof(CanSurvey));
        Empty = "";
        Heat = [];
        Lines = [];
        if (_report is not { } report)
        {
            ShowMap = false;
            Markers = [];
            Rows = [];
            Heading = "Network explorer";
            Empty = Core.RadioId == null ? "Choose a radio to explore its local history." : "";
            Caption = Snapshot = "";
            return;
        }
        Snapshot = $"{Stamp(report.Window.StartMs)} – {Stamp(report.Window.EndMs - 1)} · {report.Receptions:N0} RX";
        var rows = new List<ExplorerRow>();
        var points = new List<MapMarker>();
        var lines = new List<MapPolyline>();
        var locations = new HashSet<string>();
        var drawn = new HashSet<(string, string)>();
        void Add(ActivityStation station, string? badge = null, string? colour = null)
        {
            if (!station.Located || !locations.Add(station.Key)) return;
            points.Add(new MapMarker
            {
                Id = station.Key, Label = Label(station), Latitude = station.Lat, Longitude = station.Lon,
                Kind = station.IsRepeater ? MapMarkerKind.Repeater : MapMarkerKind.Chat,
                Color = colour ?? (station.IsRepeater ? "#2378BD" : "#168277"), Tag = station.Key, Badge = badge
            });
        }
        void Connect(ActivityStation a, ActivityStation b)
        {
            if (!a.Located || !b.Located || a.Key == b.Key || drawn.Contains((b.Key, a.Key)) || !drawn.Add((a.Key, b.Key))) return;
            lines.Add(new MapPolyline { Points = [(a.Lat, a.Lon), (b.Lat, b.Lon)], Color = "#27ABCB", Thickness = 3 });
        }

        var focus = _trail.LastOrDefault();
        if (focus?.Key is { } key && report.Stations.TryGetValue(key, out var node))
        {
            var station = node.Station;
            Heading = Label(station);
            Caption = $"{Role(node)} · {Short(station)} · {node.Seen:N0} RX · {node.FinalHops:N0} final{Signal(node)}" +
                (node.LastHeard > 0 ? $"\nLast heard {Stamp(node.LastHeard)}" : "\nNo local RX in this period");
            if (Readings(node) is { Length: > 0 } power) Caption += "\n" + power;
            Add(station, null, "#B54E1B");
            foreach (var link in report.Links.Where(l => l.From.Key == key || l.To.Key == key))
            {
                var outgoing = link.From.Key == key;
                var peer = outgoing ? link.To : link.From;
                rows.Add(StationRow(report.Stations[peer.Key], $"{(outgoing ? "To" : "From")} · {link.Count:N0}"));
                Add(peer);
                Connect(station, peer);
            }
            foreach (var path in report.Routes.Where(r => r.Hops.Any(s => s.Key == key)).Take(30))
                rows.Add(RouteRow(path));
            Empty = "No adjacent stations or complete paths in this period.";
        }
        else if (focus?.Link is { } link)
        {
            Heading = focus.Title;
            Caption = $"{CountLabel(link.Count, "reception")} with these adjacent stations. Complete relay paths are listed below.";
            rows.Add(StationRow(report.Stations[link.From.Key], "From"));
            rows.Add(StationRow(report.Stations[link.To.Key], "To"));
            Add(link.From, "1");
            Add(link.To, "2");
            Connect(link.From, link.To);
            foreach (var route in report.Routes)
            {
                for (int i = 1; i < route.Hops.Count; i++)
                {
                    if (route.Hops[i - 1].Key != link.From.Key || route.Hops[i].Key != link.To.Key) continue;
                    rows.Add(RouteRow(route));
                    break;
                }
                if (rows.Count >= 32) break;
            }
            if (rows.Count == 2) Caption = $"{link.Count:N0} receptions · No complete relay path for this pair.";
        }
        else if (focus?.Path is { } path)
        {
            Heading = $"{path.Hops.Count} relay{(path.Hops.Count == 1 ? "" : "s")} to this radio";
            Caption = $"{path.Receptions:N0} receptions · {Ago(path.LastHeard)}" +
                (path.DirectCopies > 0 ? $" · {path.DirectCopies:N0} also direct" : "");
            for (int i = 0; i < path.Hops.Count; i++)
            {
                var hop = path.Hops[i];
                rows.Add(StationRow(report.Stations[hop.Key], $"Hop {i + 1}"));
                Add(hop, (i + 1).ToString());
                if (i > 0) Connect(path.Hops[i - 1], hop);
            }
            foreach (var pair in path.Alternatives.OrderByDescending(x => x.Value))
                rows.Add(RouteRow(pair.Key, $"Alt · {pair.Value:N0}"));
        }
        else if (Routes)
        {
            Heading = $"{CountLabel(report.Routes.Count, "relay path")} · {CountLabel(report.AlternativeGroups, "packet group")} with alternatives";
            Caption = "Relay counts show how often every observed copy used that relay. Matching hashes within 90 s are grouped.";
            if (report.RoutesLimited) Caption += " First 4,096 resolved paths shown.";
            var shared = report.Stations.Values.Where(x => x.SharedBy > 0 && Matches(x.Station))
                .OrderByDescending(x => x.SharedBy).Take(3);
            foreach (var relay in shared)
            {
                var row = StationRow(relay, $"{relay.SharedBy:N0}/{report.ResolvedGroups:N0}");
                rows.Add(row with { Detail = "Shared relay · " + row.Detail });
                Add(relay.Station, null, "#B54E1B");
            }
            foreach (var common in report.Links.Where(l => Matches(l.From) || Matches(l.To)).Take(3))
            {
                rows.Add(new($"{Label(common.From)} → {Label(common.To)}", $"Adjacent stations · {common.Count:N0} RX", "Link", Link: common));
                Add(common.From);
                Add(common.To);
                Connect(common.From, common.To);
            }
            var paths = report.Routes.Where(r => r.Hops.Any(Matches)).OrderByDescending(p => p.AlternativeGroups > 0);
            foreach (var route in paths.Take(100))
            {
                rows.Add(RouteRow(route));
                if (lines.Count >= 24) continue;
                for (int i = 0; i < route.Hops.Count; i++)
                {
                    Add(route.Hops[i]);
                    if (i > 0) Connect(route.Hops[i - 1], route.Hops[i]);
                }
            }
            Empty = "No resolved links or complete relay paths in this period.";
        }
        else
        {
            var choices = report.Stations.Values.Where(x => Matches(x.Station));
            if (Health)
                choices = choices.Where(x => x.Station.IsRepeater && (!TrackedOnly || x.Watched || x.Favourite));
            if (Coverage)
                choices = choices.Where(x => x.FinalHops > 0 && x.Station.Located);
            var selected = choices.OrderByDescending(x => Health && x.Watched)
                .ThenByDescending(x => Health && x.Favourite).ThenByDescending(x => Coverage ? x.FinalHops : x.Latest)
                .ThenBy(x => x.Station.Name).ToArray();
            foreach (var item in selected)
            {
                rows.Add(StationRow(item, Coverage ? $"{item.FinalHops:N0} RX" : null, Health));
                if (Coverage || item.Latest > 0 || item.Watched || item.Favourite)
                    Add(item.Station, null, item.Watched || item.Favourite ? "#B54E1B" : null);
            }
            if (Coverage)
            {
                Heat = selected.Select(x => (x.Station.Lat, x.Station.Lon, x.FinalHops)).ToArray();
                Heading = $"{selected.Sum(n => n.FinalHops):N0} mapped RX · {CountLabel(points.Count, "station")}";
                Caption = "Warmer areas show more final-hop receptions at known station locations. Field surveys use your recorded positions.";
                Empty = "No located final hops. Keep RX logging on, or select a longer period.";
            }
            else if (Health)
            {
                Heading = $"{CountLabel(selected.Length, "repeater")} · {selected.Count(x => x.Watched || x.Favourite)} tracked";
                Caption = "Saved readings only. Voltage change spans the period. SNR change compares its two halves.";
                Empty = TrackedOnly ? "Watch a repeater on Home or mark it as a favourite." : "No local repeaters yet.";
            }
            else
            {
                Heading = $"{CountLabel(selected.Length, "station")} · {selected.Count(x => x.Seen > 0):N0} heard";
                Caption = "Choose a station to see neighbours, routes and final-hop signal.";
                Empty = "No stations in this radio’s history.";
            }
        }
        if (rows.Count != 0) Empty = "";
        else if (!CanGoBack && !string.IsNullOrWhiteSpace(Search)) Empty = "No matches. Try another name or key.";
        Rows = rows;
        Markers = points;
        Lines = lines;
        ShowMap = points.Count != 0;
        Fit();
    }
}
