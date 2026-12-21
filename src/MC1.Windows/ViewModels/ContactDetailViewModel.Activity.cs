using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Controls;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record NearbyStation(ContactRecord Contact, string Range, string Heard)
{
    public string Name => Contact.DisplayName;
}

public sealed partial class ContactDetailViewModel
{
    private IReadOnlyList<BeaconLocalAdvert> _readings = [];
    public string RegionalHeard { get; init; } = "";
    [ObservableProperty] private bool _canWatchNode;
    [ObservableProperty] private string _watchLabel = "Watch repeater";
    [ObservableProperty] private string _telemetryStamp = "";
    [ObservableProperty] private IReadOnlyList<NearbyStation> _nearby = [];
    [ObservableProperty] private IReadOnlyList<SignalObservation> _samples = [];
    [ObservableProperty] private int _sampleIndex = -1;
    [ObservableProperty] private int _rangeIndex = 2;
    [ObservableProperty] private bool _directOnly;
    [ObservableProperty] private int _metricIndex;
    [ObservableProperty] private string _sampleLabel = "";
    [ObservableProperty] private string _plotSpan = "";
    [ObservableProperty] private bool _hasSignal;

    public IReadOnlyList<string> SignalRanges { get; } = ["1 hour", "24 hours", "7 days"];
    public IReadOnlyList<string> Metrics { get; } = ["SNR · dB", "RSSI · dBm"];

    partial void OnMetricIndexChanged(int value) => RefreshPlot();
    partial void OnRangeIndexChanged(int value) => RefreshPlot();
    partial void OnDirectOnlyChanged(bool value) => RefreshPlot();
    partial void OnSampleIndexChanged(int value) => UpdateLabel();

    private void UpdateLabel() => SampleLabel = SampleIndex >= 0 && SampleIndex < Samples.Count
        ? Samples[SampleIndex].Label : "No readings in this range";

    internal static SignalObservation[] Series(IReadOnlyList<BeaconLocalAdvert> rows, DateTimeOffset now,
        int range, int metric, bool directOnly = false)
    {
        var since = now.AddHours(range switch { 0 => -1, 1 => -24, _ => -168 });
        return rows.Where(r => r.ReceivedAt >= since && r.ReceivedAt <= now && (!directOnly || r.Hops.Count == 0))
            .Select(r => (Row: r, Value: metric == 1 ? (double?)r.Rssi : r.Snr))
            .Where(p => p.Value.HasValue && double.IsFinite(p.Value.Value))
            .OrderBy(p => p.Row.ReceivedAt)
            .Select(p => new SignalObservation(p.Row.ReceivedAt, p.Value!.Value,
                $"{p.Value:0.#} {(metric == 1 ? "dBm" : "dB")} · {(p.Row.Hops.Count == 0 ? "Direct" : "Last hop")} · {p.Row.ReceivedAt.LocalDateTime:MMM d, HH:mm:ss}"))
            .ToArray();
    }

    private void RefreshPlot()
    {
        var series = Series(_readings, DateTimeOffset.UtcNow, RangeIndex, MetricIndex, DirectOnly);
        if (Samples.SequenceEqual(series) && SampleLabel.Length != 0) return;
        Samples = series;
        SampleIndex = Samples.Count - 1;
        UpdateLabel();
        PlotSpan = Samples.Count > 1 ?
            $"{Samples[0].Time.LocalDateTime:MMM d, HH:mm} – {Samples[^1].Time.LocalDateTime:MMM d, HH:mm}" : "";
    }

    private void ReadSignal(IReadOnlyList<BeaconLocalAdvert> rows)
    {
        var wasEmpty = !HasSignal;
        _readings = rows;
        HasSignal = rows.Any(r => r.Rssi.HasValue || (r.Snr is { } s && double.IsFinite(s)));
        if (wasEmpty) MetricIndex = rows.Any(r => r.Snr is { } s && double.IsFinite(s)) ? 0 : 1;
        RefreshPlot();
    }

    private bool WatchingCurrent => Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(Contact.RadioId)
        ?.PublicKeyHex == PublicKey;

    private void UpdateWatch() => WatchLabel = WatchingCurrent ? "Stop watching" : "Watch repeater";

    [RelayCommand]
    private Task WatchNode() => Guard(async () =>
    {
        if (!CanWatchNode || Contact.IsBlocked) return;
        var start = !WatchingCurrent;
        if (await _main.Home.Watch.SetFromProfileAsync(Contact.RadioId, PublicKey, start))
            ActionResult = start ? "Watching on Home. Adjust return alerts there." : "Repeater watch stopped.";
        UpdateWatch();
    });

    [RelayCommand]
    private Task OpenNearby(NearbyStation row) => Guard(() => ContactProfile.OpenAsync(row.Contact));

    internal static IReadOnlyList<NearbyStation> Nearest(ContactRecord target, IReadOnlyList<ContactRecord> contacts,
        IReadOnlyList<DiscoveredNodeRecord> discovered, long now)
    {
        if (!target.HasLocation || target.IsBlocked) return [];
        return contacts.Concat(discovered.Select(ContactProfile.FromDiscovery))
            .Where(c => c.RadioId == target.RadioId && c.PublicKey.Length == 32)
            .DistinctBy(c => c.PublicKeyHex) // A blocked saved identity takes precedence over its discovery.
            .Where(c => !c.IsBlocked && c.HasLocation && c.PublicKeyHex != target.PublicKeyHex &&
                c.LastHeard > 0 && c.LastHeard >= now - 86_400_000 && c.LastHeard <= now)
            .Select(c => (Record: c, Distance: RfCalculator.Distance(target.Latitude, target.Longitude, c.Latitude, c.Longitude)))
            .Where(p => p.Distance <= 25_000).OrderBy(p => p.Distance).Take(4)
            .Select(p => new NearbyStation(p.Record, Formatters.Distance(p.Distance), Formatters.AgoMs(p.Record.LastHeard)))
            .ToArray();
    }

    // Use only snapshots already stored on this radio. Profile views never send a telemetry request.
    private void LoadSnapshot(NodeSnapshotRecord? snapshot)
    {
        if (snapshot == null || snapshot.CapturedAt < _telemetryAt || Contact.IsBlocked) return;
        var data = SnapshotRows(snapshot);
        if (data.Count == 0) return;
        if (_telemetryAt == snapshot.CapturedAt && HasTelemetry)
        {
            TelemetryStamp = "Saved · " + Formatters.AgoMs(snapshot.CapturedAt);
            return;
        }
        Telemetry.Clear();
        foreach (var row in data) Telemetry.Add(row);
        _telemetryAt = snapshot.CapturedAt;
        TelemetryStamp = "Saved · " + Formatters.AgoMs(snapshot.CapturedAt);
        HasTelemetry = true;
    }

    private long _telemetryAt;

    internal static List<DetailRow> SnapshotRows(NodeSnapshotRecord snapshot)
    {
        var rows = new List<DetailRow>();
        if (snapshot.TelemetryJson is { Length: > 0 and < 65536 } json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    foreach (var p in doc.RootElement.EnumerateArray().Take(16))
                        if (p.ValueKind == JsonValueKind.Object &&
                            p.TryGetProperty("name", out var label) && label.ValueKind == JsonValueKind.String &&
                            p.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String &&
                            label.GetString() is { Length: > 0 and <= 64 } name &&
                            text.GetString() is { Length: > 0 and <= 160 } value)
                            rows.Add(new(name, value));
            }
            catch (JsonException) { }
        }
        if (rows.Count == 0 && snapshot.BatteryMv is > 0)
            rows.Add(new("Battery", $"{snapshot.BatteryMv / 1000.0:0.00} V"));
        if (snapshot.NoiseFloor != null) rows.Add(new("Noise floor", $"{snapshot.NoiseFloor} dBm"));
        if (snapshot.PacketsReceived != null) rows.Add(new("Packets received", $"{snapshot.PacketsReceived:N0}"));
        return rows;
    }
}
