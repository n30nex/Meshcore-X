using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public sealed record ActivityItem(string Title, string Detail, string Note, MapMarker? Marker, ActivityLink? Link = null);

public partial class MapActivityWindow : Window
{
    private const string Format = "yyyy-MM-dd HH:mm";
    private static readonly int[] Minutes = [15, 60, 1440, 10080];
    private readonly string _radio;
    private readonly bool _antenna;
    private readonly CancellationTokenSource _stop = new();
    private MapMarker[] _markers = [];
    private MapActivityReport? _report;
    private long? _last;
    private bool _busy, _sync;

    public MapActivityWindow() : this(AppHost.Core?.RadioId ?? "", false) { }

    public MapActivityWindow(string radioId, bool antenna)
    {
        InitializeComponent();
        _radio = radioId;
        _antenna = antenna;
        Heading.Text = Title = antenna ? "Antenna A/B" : "RX activity heatmap";
        Period.ItemsSource = new[] { "15 minutes", "1 hour", "24 hours", "7 days" };
        Period.SelectedIndex = 2;
        Period.SelectionChanged += (_, _) => { if (_antenna) SetTimes(); };
        Dates.IsVisible = Reset.IsVisible = antenna;
        Latest.IsVisible = Pins.IsVisible = Heat.IsVisible = Links.IsVisible = !antenna;
        Apply.Content = antenna ? "Compare" : "Refresh";
        AntennaKey.IsVisible = antenna;
        HeatKey.IsVisible = !antenna;
        Explanation.Text = "Station estimates use direct flood adverts and unique local repeater matches on the last flood hop. Pins use saved locations. " +
            (antenna ? "B − A compares station medians. Traffic, logging gaps and movement can affect results. No antenna gain is inferred." :
                "Heat includes repeated receptions. Distinct counts use payload hashes. Density changes with zoom and does not measure coverage.");
        Opened += async (_, _) => await LoadAsync(true);
        Closed += (_, _) => { _stop.Cancel(); _stop.Dispose(); };
        Pins.IsCheckedChanged += (_, _) => UpdateMarkers();
        Links.IsCheckedChanged += (_, _) =>
        {
            Pins.IsEnabled = Links.IsChecked != true;
            if (_report != null) Display(_report);
        };
        Results.SelectionChanged += (_, _) =>
        {
            if (Results.SelectedItem is ActivityItem { Link: { } link } && _report != null)
            {
                Heat.SetLinks(_report.Links, link);
                Fit([link.From, link.To]);
                return;
            }
            if (_sync || Results.SelectedItem is not ActivityItem { Marker: { } m }) return;
            Map.CenterLatitude = m.Latitude;
            Map.CenterLongitude = m.Longitude;
            Map.Zoom = Math.Max(Map.Zoom, 10);
            Pins.IsChecked = true;
            Map.SelectedMarker = m;
        };
        Map.PropertyChanged += (_, e) =>
        {
            if (e.Property != MapControl.SelectedMarkerProperty || Map.SelectedMarker is not { } marker) return;
            _sync = true;
            Results.SelectedIndex = Array.FindIndex(_items, item => item.Marker == marker);
            Results.ScrollIntoView(Results.SelectedIndex);
            _sync = false;
        };
    }

    private ActivityItem[] _items = [];
    private int Duration => Minutes[Math.Max(0, Period.SelectedIndex)];

    private void SetTimes()
    {
        if (_last is not { } last) return;
        var end = Time.FromMs(last / 60000 * 60000 + 60000);
        string Local(int ago) => end.AddMinutes(-ago * Duration).ToLocalTime().ToString(Format, CultureInfo.InvariantCulture);
        StartA.Text = Local(2);
        EndA.Text = StartB.Text = Local(1);
        EndB.Text = Local(0);
    }

    private static long Parse(TextBox box)
    {
        if (!DateTime.TryParseExact(box.Text?.Trim(), Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            || TimeZoneInfo.Local.IsInvalidTime(d) || TimeZoneInfo.Local.IsAmbiguousTime(d))
            throw new FormatException("Use yyyy-MM-dd HH:mm and avoid ambiguous or missing hours at daylight saving changes.");
        return new DateTimeOffset(d).ToUnixTimeMilliseconds();
    }

    private async Task LoadAsync(bool initial)
    {
        if (_busy || string.IsNullOrWhiteSpace(_radio)) return;
        _busy = true;
        Apply.IsEnabled = false;
        Status.Text = "Reading local RX history…";
        var token = _stop.Token;
        var db = AppHost.Core.Db;
        try
        {
            var range = await Task.Run(() => db.GetActivityRange(_radio), token);
            if (token.IsCancellationRequested) return;
            if (range is not { } r)
            {
                Range.Text = "No saved RX entries for this radio.";
                Status.Text = "Enable RX logging and refresh after a reception.";
                Clear();
                return;
            }
            Range.Text = $"Saved RX   {Date(r.First)} – {Date(r.Last)}   ·   Local time";
            _last = r.Last;
            if (_antenna && (initial || string.IsNullOrWhiteSpace(StartA.Text))) SetTimes();
            ActivityWindow a = _antenna ? new(Parse(StartA), Parse(EndA)) :
                ActivityWindow.EndingAt(Latest.IsChecked == true ? r.Last : Time.Now(), TimeSpan.FromMinutes(Duration));
            ActivityWindow? b = _antenna ? new(Parse(StartB), Parse(EndB)) : null;
            var report = await Task.Run(() => MapActivity.Read(db, _radio, a, b, token), token);
            if (!token.IsCancellationRequested) Display(report);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            Clear();
            Status.Text = ex is FormatException or ArgumentException ? ex.Message : "Unable to read local RX history. Refresh to try again.";
        }
        finally
        {
            _busy = false;
            Apply.IsEnabled = true;
        }
    }

    private void Clear()
    {
        _report = null;
        Heat.SetLinks([]);
        Results.ItemsSource = _items = [];
        Stations.Text = "";
        _markers = [];
        UpdateMarkers();
        Heat.SetPoints(Map, []);
    }

    private static string Date(long ms) => Time.FromMs(ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    private static string Signal(double? n) => n?.ToString("0.#") ?? "—";
    private static string Delta(double? n) => n?.ToString("+0.#;-0.#;0") ?? "—";
    private static string Summary(ActivitySample s)
    {
        var c = s.Counts;
        var unknown = c.Unhashed > 0 ? $" · {c.Unhashed} unhashed" : "";
        return $"{c.Total:N0} RX ({s.PerHour:0.#}/h) · {c.Distinct:N0} distinct · {c.Repeats:N0} repeats{unknown} · {s.Identified:N0} identified · {s.Mapped:N0} mapped";
    }

    private string Detail(ActivityCounts? c)
    {
        if (c == null) return "No RX";
        var counts = $"{c.Total} RX · {c.Distinct} distinct · {c.Repeats} repeats";
        if (_antenna) counts += $"\n{c.DirectAdverts} direct adverts · {c.Total - c.DirectAdverts} via relay";
        string Spread(double? min, double? max) => !_antenna || min == max ? "" : $" [{Signal(min)}…{Signal(max)}]";
        return $"{counts}\nSNR {Signal(c.MedianSnr)}{Spread(c.MinSnr, c.MaxSnr)} dB · RSSI {Signal(c.MedianRssi)}{Spread(c.MinRssi, c.MaxRssi)} dBm";
    }

    private ActivityItem Item(ActivityRow row)
    {
        var s = row.Station;
        var title = s.Name == s.Key[..8] ? s.Name : $"{s.Name}  ·  {s.Key[..8]}";
        var marker = s.Located ? new MapMarker
        {
            Id = s.Key, Label = title, Latitude = s.Lat, Longitude = s.Lon, Kind = MapMarkerKind.Hop,
            Color = row.Matched ? "#8841CE" : row.A == null ? "#0A996B" : "#2167DA",
            Badge = _antenna ? row.Matched ? "AB" : row.A == null ? "B" : "A" : null
        } : null;
        var detail = _antenna ? $"A   {Detail(row.A)}\nB   {Detail(row.B)}" : Detail(row.A);
        var note = row.Matched ? $"Δ SNR {Delta(row.SnrDelta)} dB · Δ RSSI {Delta(row.RssiDelta)} dB" :
            $"Last RX {Date((row.A ?? row.B)!.LastMs)}";
        if (!_antenna) note += $" · {row.A!.DirectAdverts} direct adverts";
        if (!s.Located) note += " · No location";
        return new(title, detail, note, marker);
    }

    private void Display(MapActivityReport report)
    {
        _report = report;
        var a = report.A;
        var matched = report.Rows.Count(row => row.Matched);
        Status.Text = report.B is { } b ?
            $"A   {Summary(a)}\nB   {Summary(b)}\n{matched} matched stations   ·   Median change in SNR {Delta(report.PairedSnrDelta)} dB   ·   RSSI {Delta(report.PairedRssiDelta)} dB" :
            $"{Date(a.Window.StartMs)} – {Date(a.Window.EndMs - 1)}\n{Summary(a)}";
        var links = Links.IsChecked == true;
        _items = links ? report.Links.Select(link => new ActivityItem(
            $"{link.From.Name} → {link.To.Name}",
            $"{link.Total} RX · {link.Distinct} distinct · {link.Repeats} repeats\nLast heard {Date(link.LastMs)}",
            $"Local RX · {link.From.Key[..8]} → {link.To.Key[..8]}", null, link)).ToArray()
            : report.Rows.Select(Item).ToArray();
        Results.ItemsSource = _items;
        _markers = _items.Select(i => i.Marker).OfType<MapMarker>().ToArray();
        Stations.Text = links ? $"{_items.Length} directed links · Local flood paths\nAdjacent mapped relays only" :
            _items.Length == 0 ? "No identified stations. Try a wider interval or check the saved dates." :
            $"{_items.Length} stations · {_markers.Length} with locations\nMedian final-hop signal" + (_antenna ? " [min…max]" : "");
        UpdateMarkers();
        Heat.SetLinks(links ? report.Links : []);
        if (!_antenna) Heat.SetPoints(Map, report.Rows.Where(r => r.Station.Located)
            .Select(r => (r.Station.Lat, r.Station.Lon, r.A!.Total)).ToList());
        Fit();
    }

    private void UpdateMarkers()
    {
        Map.SelectedMarker = null;
        Map.Markers = _antenna || Pins.IsChecked == true ? _markers : null;
    }

    private void Fit()
    {
        if (_report == null) return;
        var locations = _report.Rows.Select(r => r.Station).Where(s => s.Located);
        if (Links.IsChecked == true)
        {
            Heat.SetLinks(_report.Links);
            locations = locations.Concat(_report.Links.SelectMany(l => new[] { l.From, l.To }));
        }
        Fit(locations.ToArray());
    }

    private void Fit(ActivityStation[] locations)
    {
        if (locations.Length == 0) return;
        var north = locations.Max(m => m.Lat);
        var south = locations.Min(m => m.Lat);
        var west = locations.Min(m => m.Lon);
        var east = locations.Max(m => m.Lon);
        var start = MapMath.ToPixel(north, west, 0);
        var end = MapMath.ToPixel(south, east, 0);
        (Map.CenterLatitude, Map.CenterLongitude) = MapMath.FromPixel((start.X + end.X) / 2, (start.Y + end.Y) / 2, 0);
        Map.Zoom = Math.Min(13, MapMath.FitZoom(north, south, west, east, Map.Bounds.Width, Map.Bounds.Height));
    }

    private async void Refresh(object? sender, RoutedEventArgs e) => await LoadAsync(false);
    private void ResetTimes(object? sender, RoutedEventArgs e) => SetTimes();
    private void FitAll(object? sender, RoutedEventArgs e) => Fit();
    private void ZoomIn(object? sender, RoutedEventArgs e) => Map.ZoomBy(1);
    private void ZoomOut(object? sender, RoutedEventArgs e) => Map.ZoomBy(-1);
    private void Dismiss(object? sender, RoutedEventArgs e) => Close();
}
