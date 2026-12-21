using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Controls;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record InboundRoute(string When, string Path, string Signal, string Hint);

/// <summary>Each reception contributes one observation. Group by the encoded route before
/// resolving any names, so unrelated prefixes with the same label never merge.</summary>
public sealed record ContactReceptionSummary(string Path, string Frequency, string TypicalSignal, string SignalLabel)
{
    public static ContactReceptionSummary Empty { get; } = new("—", "", "—", "Typical signal");

    internal static ContactReceptionSummary From(IReadOnlyList<BeaconLocalAdvert> rows, Func<string, string> label)
    {
        if (rows.Count == 0) return Empty;
        var ranked = rows.GroupBy(r => string.Join("/", r.Hops), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ToArray();
        var top = ranked[0]; // The first group is the most recent on a tie.
        bool tie = ranked.Length > 1 && ranked[1].Count() == top.Count();
        string count = $"{top.Count()} of {rows.Count}" + (tie ? " · tied" : "");
        var snr = rows.Select(r => r.Snr).OfType<double>().Where(double.IsFinite).Order().ToArray();
        var values = snr.Length > 0 ? snr : rows.Select(r => r.Rssi).OfType<int>().Select(x => (double)x).Order().ToArray();
        int n = values.Length;
        var signal = n == 0 ? "—" : $"{(values[n / 2] + values[(n - 1) / 2]) / 2:0.#} " + (snr.Length > 0 ? "dB" : "dBm");
        return new(DescribePath(top.First(), label), count, signal,
            n == 0 ? "Typical signal" : snr.Length > 0 ? "Typical SNR" : "Typical RSSI");
    }

    internal static string DescribePath(BeaconLocalAdvert row, Func<string, string> label) =>
        row.Hops.Count == 0 ? "Direct" : string.Join(" → ", row.Hops.Select(label));
}

public sealed partial class ContactDetailViewModel
{
    private CancellationTokenSource? _loading;
    private long _lastAdvertReception;
    internal bool Paused { get; private set; }
    [ObservableProperty] private ContactReceptionSummary _reception = ContactReceptionSummary.Empty;
    [ObservableProperty] private IReadOnlyList<MapMarker> _locationMarkers = [];
    [ObservableProperty] private double _profileLatitude;
    [ObservableProperty] private double _profileLongitude;
    [ObservableProperty] private bool _showLocationMap;
    [ObservableProperty] private bool _metric;
    [ObservableProperty] private string _distance = "";
    [ObservableProperty] private bool _advanced;
    [ObservableProperty] private string _locationText = "";
    [ObservableProperty] private string _lastHeard = "";
    [ObservableProperty] private string _sampleNote = "Reading local RX log…";
    [ObservableProperty] private IReadOnlyList<InboundRoute> _recentPaths = [];

    internal void Pause()
    {
        Paused = true;
        _loading?.Cancel();
        Beacon.Cancel();
    }

    internal void UpdateTimes()
    {
        var time = Math.Max(Contact.LastHeard, _lastAdvertReception);
        LastHeard = time > 0 ? $"Last heard {Formatters.AgoMs(time)}" : "No local reception time";
    }

    internal void UpdateLocation()
    {
        var c = Contact;
        var point = new PropagationPoint(c.DisplayName, c.Latitude, c.Longitude);
        Metric = Core.Settings.Current.UseMetricUnits;
        HasLocation = point.Located;
        ShowLocationMap = HasLocation && Core.Settings.Current.ShowMapPreviews;
        LocationText = HasLocation ? Formatters.Coordinates(c.Latitude, c.Longitude) : "No location advertised";
        var local = Core.RadioId == c.RadioId && Core.SelfInfo is { } self
            ? new PropagationPoint(self.Name, self.Latitude, self.Longitude) : null;
        Distance = HasLocation && local is { Located: true }
            ? $"≈ {Formatters.Distance(RfCalculator.Distance(local.Location.Lat, local.Location.Lon, c.Latitude, c.Longitude))}"
            : "";
        if (!ShowLocationMap)
        {
            if (LocationMarkers.Count != 0) LocationMarkers = [];
            return;
        }
        if (LocationMarkers is [var previous] && previous.Label == c.DisplayName &&
            previous.Latitude == c.Latitude && previous.Longitude == c.Longitude && previous.Color == Color) return;
        ProfileLatitude = c.Latitude;
        ProfileLongitude = c.Longitude;
        LocationMarkers = [new MapMarker
        {
            Id = c.Id, Label = c.DisplayName, Latitude = c.Latitude, Longitude = c.Longitude, Color = Color,
            Kind = c.ContactType switch
            {
                ContactType.Repeater => MapMarkerKind.Repeater, ContactType.Room => MapMarkerKind.Room,
                ContactType.Sensor => MapMarkerKind.Sensor, _ => MapMarkerKind.Chat
            }
        }];
    }

    internal void LoadHistory()
    {
        if (string.IsNullOrWhiteSpace(Contact.RadioId) || Contact.RadioId != Core.RadioId)
        {
            SampleNote = "No local radio selected.";
            return;
        }
        if (_loading is { IsCancellationRequested: false }) return;
        Paused = false;
        _ = ReadHistoryAsync();
    }

    [RelayCommand] private void RefreshHistory() => LoadHistory();

    private async Task ReadHistoryAsync()
    {
        using var request = _loading = new CancellationTokenSource();
        var ct = request.Token;
        var contact = Contact;
        var db = Core.Db;
        try
        {
            // Delay rapid arrow-key selections. Only the local radio's RX log is read automatically.
            await Task.Delay(100, ct);
            var (rows, stations, snapshot, nearby) = await Task.Run(() =>
            {
                var now = DateTimeOffset.UtcNow;
                var adverts = db.GetBeaconLocalAdverts(contact.RadioId, contact.PublicKey, now.AddDays(-7), 512)
                    .Where(a => a.ReceivedAt <= now).ToList();
                ct.ThrowIfCancellationRequested();
                var contacts = db.GetContacts(contact.RadioId);
                var discovered = db.GetDiscoveredNodes(contact.RadioId);
                var known = LocalRelay.Snapshot(contacts, discovered)
                        .Where(c => c.Type == ContactType.Repeater).ToArray();
                var latest = db.GetLatestTelemetry(contact.RadioId, contact.PublicKey, now.ToUnixTimeMilliseconds());
                ct.ThrowIfCancellationRequested();
                return (adverts, known, latest, Nearest(contact, contacts, discovered, now.ToUnixTimeMilliseconds()));
            }, ct);
            if (ct.IsCancellationRequested || Core.RadioId != contact.RadioId) return;
            CanWatchNode = Contact.ContactType == ContactType.Repeater && !Contact.IsBlocked &&
                stations.Any(s => s.Key == PublicKey && !s.Blocked);
            UpdateWatch();
            LoadSnapshot(snapshot);
            Nearby = nearby;
            string Label(string hash)
            {
                var candidates = stations.Where(s => s.Key.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                return candidates is [{ Blocked: false } station] ? station.Name :
                    (Advanced ? $"{hash}?" : "Unknown relay");
            }
            static string Signal(BeaconLocalAdvert row) =>
                string.Join(" · ", new[] { row.Snr is { } snr ? $"SNR {snr:0.#} dB" : null,
                    row.Rssi is { } rssi ? $"RSSI {rssi} dBm" : null }.OfType<string>());
            static string Tip(BeaconLocalAdvert row) =>
                $"{row.ReceivedAt.LocalDateTime:g}   {Signal(row)}";
            _lastAdvertReception = rows.FirstOrDefault()?.ReceivedAt.ToUnixTimeMilliseconds() ?? 0;
            UpdateTimes();
            Reception = ContactReceptionSummary.From(rows, Label);
            ReadSignal(rows);
            RecentPaths = rows.Take(3).Select(row => new InboundRoute(
                $"{row.ReceivedAt.LocalDateTime:MMM d} · {Formatters.Clock(row.ReceivedAt)}",
                ContactReceptionSummary.DescribePath(row, Label),
                Signal(row), Tip(row) + "\n" + string.Join(" → ", row.Hops))).ToArray();
            SampleNote = rows.Count == 0 ? (Core.Settings.Current.RxLogEnabled
                ? "No local adverts in the last 7 days." : "RX logging is off. Enable it in Settings to record adverts.")
                : L.Plural(rows.Count, "{0} reception", "{0} receptions") + " · " +
                    L.Plural(rows.Select(r => string.Join("/", r.Hops)).Distinct().Count(), "{0} path", "{0} paths") +
                    (rows.Count == 512 ? " · latest 512 only" : "") +
                    (Reception.TypicalSignal == "—" ? " · no signal readings" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Core.Log.Warn("Contact history", ex.GetType().Name);
                SampleNote = "Couldn’t read the local RX log. Refresh to try again.";
            }
        }
        finally { if (_loading == request) _loading = null; }
    }
}
