using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class MapViewModel
{
    private sealed record CoverageNote(string Title, string Detail, bool Private = false);

    public IReadOnlyList<string> CoverageModes { get; } = ["Last hop · 24 h", "Relay traffic", "Field survey"];
    public IReadOnlyList<string> RelayWindows { get; } = ["15 min", "1 h", "6 h", "24 h"];
    public IReadOnlyList<string> RelayWeights { get; } = ["Unique", "Repeats", "All RX"];
    public IReadOnlyList<string> SurveyFilters { get; } = ["All results", "Heard", "Reach", "No reply"];
    [ObservableProperty] private int _coverageMode;
    [ObservableProperty] private int _relayInterval = 1;
    [ObservableProperty] private int _relayMetric;
    [ObservableProperty] private int _surveyFilter;
    [ObservableProperty] private bool _selectionIsSurvey;
    public bool SurveyVisible => ShowHeat && CoverageMode == 2;
    public bool HeatVisible => ShowHeat && !SurveyVisible;
    public bool RelayVisible => ShowHeat && CoverageMode == 1;
    private TimeSpan RelayDuration => TimeSpan.FromMinutes(RelayInterval switch { 0 => 15, 2 => 360, 3 => 1440, _ => 60 });

    partial void OnCoverageModeChanged(int value)
    {
        CloseOptions();
        UpdateCoverageMode();
        LayersChanged();
    }

    private (double Lat, double Lon, double Zoom)? _beforeSurvey;
    private void UpdateCoverageMode()
    {
        SelectedMarker = null;
        OnPropertyChanged(nameof(SurveyVisible));
        OnPropertyChanged(nameof(HeatVisible));
        OnPropertyChanged(nameof(RelayVisible));
        if (SurveyVisible)
        {
            _beforeSurvey ??= (CenterLatitude, CenterLongitude, Zoom);
            ShowRecentPaths = false;
            ShowLive = false;
            ShowRegional = false;
        }
        else if (_beforeSurvey is { } previous)
        {
            _beforeSurvey = null;
            (CenterLatitude, CenterLongitude, Zoom) = previous;
        }
        // Keep the common route snapshot while switching presets. Relay data is
        // optional and loading its window never invalidates recent paths.
    }

    partial void OnRelayIntervalChanged(int value)
    {
        if (!RelayVisible) return;
        _snapshot = null;
        UpdateFeeds();
    }

    partial void OnRelayMetricChanged(int value) => ComposeLayers();

    private string ComposeRelays(MapSnapshot snapshot, List<MapMarker> markers,
        List<(double, double, int)> heat, HashSet<(double Lat, double Lon)> points)
    {
        if (snapshot.Activity.Relays is not { } report) return "Loading relay traffic…";
        int Weight(ActivityCounts counts) => RelayMetric switch { 1 => counts.Repeats, 2 => counts.Total, _ => counts.Distinct };
        static string Describe(ActivityCounts counts) =>
            $"{counts.Distinct:N0} unique · {counts.Repeats:N0} repeats" +
            (counts.Unhashed == 0 ? "" : $" · {counts.Unhashed:N0} unhashed");
        var locations = new HashSet<(double, double)>();
        int displayed = 0;
        foreach (var row in report.Stations)
        {
            var station = row.Station;
            var counts = row.A!;
            var weight = Weight(counts);
            if (weight <= 0) continue;
            displayed++;
            heat.Add((station.Lat, station.Lon, weight));
            points.Add((station.Lat, station.Lon));
            locations.Add((station.Lat, station.Lon));
            markers.Add(new MapMarker
            {
                Id = "relay:" + station.Key, Latitude = station.Lat, Longitude = station.Lon,
                Label = station.Name, Kind = MapMarkerKind.Hop, Color = "#006A85",
                Badge = weight > 999 ? "999+" : weight.ToString(),
                Tag = new CoverageNote("Relay · local RX", $"{Describe(counts)}\nLast seen {Time.FromMs(counts.LastMs).LocalDateTime:HH:mm:ss}")
            });
        }
        markers.RemoveAll(m => m.Kind != MapMarkerKind.Hop && locations.Contains((m.Latitude, m.Longitude)));
        if (displayed == 0 && report.Stations.Count > 0 && RelayMetric != 2)
            return "No matching relays. Try All RX.";
        return $"{displayed:N0} mapped relays · {Describe(report.Packets)}";
    }

    // Recording stays in memory. Save is a separate, explicit local action.
    private readonly SignalSurvey _survey = new();
    private readonly DispatcherTimer _surveyTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private volatile RepeaterIndex? _surveyIndex;
    private bool _indexDirty;
    private ISurveyGps? _gps;
    private int _indexGeneration;
    private bool _surveyDirty;
    private int _surveySession;
    [ObservableProperty] private bool _followSurvey = true;
    [ObservableProperty] private bool _colourBySignal = true;
    partial void OnColourBySignalChanged(bool value)
    {
        if (SurveyVisible) ComposeSurvey();
    }
    private bool _surveyDisposed;
    [ObservableProperty] private bool _surveyRecording;
    [ObservableProperty] private string _surveyCoordinates = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(OfferScreenOffGps))] private bool _useSurveyGps;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TrackingHint))] private bool _screenOffGps;
    public bool OfferScreenOffGps => OperatingSystem.IsAndroid() && UseSurveyGps;
    partial void OnUseSurveyGpsChanged(bool value)
    {
        if (!value) ScreenOffGps = false;
    }
    [ObservableProperty] private string _surveyStatus = "";
    [ObservableProperty] private string _surveySummary = "";
    [ObservableProperty] private string _surveyLegend = "";
    public bool HasSurveyGps => SurveyLocation.Provider != null;
    public string TrackingLabel => OperatingSystem.IsAndroid() ? "Track with phone GPS" : "Track with Windows location";
    public string TrackingHint => !OperatingSystem.IsAndroid() ? "Only fresh positions within 75 m accuracy."
        : ScreenOffGps ? "GPS stays on when you leave XCAN. Stop this survey from the Bluetooth notification."
        : "Keep XCAN in front while moving.";

    private void InitializeSurvey()
    {
        _surveyTimer.Tick += (_, _) =>
        {
            if (!CheckSurveyConnection()) return;
            if (_indexDirty)
            {
                _indexDirty = false;
                _ = RefreshSurveyIndex();
            }
            if (UseSurveyGps)
                SurveyStatus = _survey.PositionAt(Time.Now()) == null ? "Waiting for a fresh GPS fix…"
                    : ScreenOffGps ? "Recording · GPS with screen off" : "Recording · GPS";
            if (_active && SurveyVisible && _surveyDirty) ComposeSurvey();
        };
        OnStatus(() =>
        {
            var lost = !Core.IsReady;
            Ui(() =>
            {
                if (lost && SurveyRecording) StopRecording("Disconnected · start again after reconnecting.", true);
                CheckSurveyConnection();
            });
        });
        OnData(change =>
        {
            if (_survey.Radio == null || change.Kind is not (DataKind.Contacts or DataKind.Discovered or DataKind.Radio)) return;
            Ui(() =>
            {
                if (_surveyDisposed || !CheckSurveyConnection() || change.Kind == DataKind.Radio) return;
                // Suppress hits until we have rechecked ambiguous prefixes. Coalesce a
                // complete contact sync into at most one index rebuild per tick.
                ++_indexGeneration;
                _surveyIndex = null;
                _indexDirty = true;
            });
        });
        Track(() =>
        {
            _surveyDisposed = true;
            StopRecording("");
            _survey.Clear();
        });
    }

    private bool CheckSurveyConnection()
    {
        if (_surveyDisposed) return false;
        if (_historyRadio != null && _historyRadio != Core.RadioId) ResetHistory();
        if (_noteRadio != null && _noteRadio != Core.RadioId) { _notes.Clear(); _noteRadio = null; }
        if (!Core.IsReady || (_survey.Radio != null && _survey.Radio != Core.RadioId))
        {
            FieldSignal = "Waiting for a signal";
            AudibleSignal = false;
        }
        if (_survey.Radio != null && _survey.Radio != Core.RadioId)
        {
            StopRecording("");
            _survey.Clear();
            UnsavedSurvey = false;
            _surveyDirty = false;
            SurveyCoordinates = "";
            if (_active && SurveyVisible) ComposeSurvey();
        }
        if (SurveyRecording && !Core.IsReady) StopRecording("Disconnected · start again after reconnecting.", true);
        return SurveyRecording;
    }

    private async Task RefreshSurveyIndex()
    {
        if (_survey.Radio is not { } radio) return;
        var generation = ++_indexGeneration;
        try
        {
            var db = Core.Db;
            var index = await Task.Run(() => RepeaterIndex.Load(db, radio));
            if (generation == _indexGeneration && CheckSurveyConnection()) _surveyIndex = index;
        }
        catch (Exception)
        {
            if (generation == _indexGeneration) StopRecording("Could not load repeaters. Start again.");
        }
    }

    [RelayCommand]
    private void UseMapCentre() => SurveyCoordinates = new SurveyPosition(CenterLatitude, CenterLongitude).ToString();

    [RelayCommand]
    private async Task UsePcPosition()
    {
        if (AppHost.GetPcLocation is not { } locate) return;
        var position = await locate();
        if (SurveyRecording || _surveyDisposed || SurveyBusy) return;
        if (position is { } point) SurveyCoordinates = new SurveyPosition(point.Lat, point.Lon).ToString();
        else SurveyStatus = "Location unavailable. Enter a stationary position.";
    }

    [RelayCommand]
    private async Task StartSurvey()
    {
        if (SurveyRecording || _surveyDisposed || SurveyBusy || Core.Messages.ScreenLocked) return;
        if (!Core.IsReady || Core.RadioId is not { } radio)
        {
            SurveyStatus = "Connect a companion radio first.";
            return;
        }
        var stationary = UseSurveyGps ? null : SurveyPosition.Parse(SurveyCoordinates);
        if (!UseSurveyGps && stationary == null)
        {
            SurveyStatus = "Enter latitude, longitude or choose the map centre.";
            return;
        }
        HistoryOpen = false;
        if (_loadedSession != null && !UnsavedSurvey)
        {
            _survey.Clear();
            _loadedSession = null;
            SelectedMarker = null;
        }
        _survey.Start(radio, stationary, Time.Now());

        SurveyRecording = true;
        SurveyStatus = "Loading local repeaters…";
        await RefreshSurveyIndex();
        if (!CheckSurveyConnection()) return;
        Core.RxLog.EntryAdded += SurveyReception;
        Core.RepeaterProbeCompleted += SurveyProbe;
        _surveyTimer.Start();
        if (UseSurveyGps)
        {
            _gps = SurveyLocation.Provider;
            if (_gps == null) { StopRecording("GPS unavailable."); return; }
            SurveyStatus = "Waiting for a fresh GPS fix…";
            var session = ++_surveySession;
            _gps.Start((point, at, accuracy) => Ui(() =>
            {
                if (session != _surveySession || !SurveyRecording) return;
                _survey.UpdateGps(point, at, accuracy);
                if (_active && SurveyVisible && !Core.Messages.ScreenLocked && FollowSurvey &&
                    _survey.PositionAt(at) is { } tracked && tracked == point)
                {
                    CenterLatitude = point.Latitude;
                    CenterLongitude = point.Longitude;
                    if (Zoom < 11) Zoom = 14;
                }
            }), error => Ui(() =>
            {
                if (session == _surveySession && SurveyRecording) StopRecording(error, true);
            }), screenOff: OfferScreenOffGps && ScreenOffGps);
        }
        else SurveyStatus = $"Recording · fixed at {stationary}";
        if (SurveyVisible && _active) ComposeSurvey();
    }

    [RelayCommand] private void StopSurvey() => StopRecording("Recording stopped.");
    private void StopRecording(string status, bool interrupted = false)
    {
        ++_indexGeneration;
        ++_surveySession;
        _surveyTimer.Stop();
        _indexDirty = false;
        _gps?.Stop();
        _gps = null;
        ScreenOffGps = false; // Each survey requires a fresh opt-in.
        Core.RxLog.EntryAdded -= SurveyReception;
        Core.RepeaterProbeCompleted -= SurveyProbe;
        _survey.Stop(interrupted);
        if (_surveyDirty && _survey.Points.Count > 0) UnsavedSurvey = true;
        _surveyIndex = null;
        SurveyRecording = false;
        SurveyStatus = status;
        if (!_surveyDisposed && _active && SurveyVisible) ComposeSurvey();
    }

    [RelayCommand]
    private void ClearSurvey()
    {
        if (SurveyRecording || SurveyBusy) return;
        _survey.Clear();
        _surveyDirty = false;
        _loadedSession = null;
        UnsavedSurvey = false;
        SurveyStatus = SurveyCoordinates = "";
        SelectedMarker = null;
        ComposeSurvey();
    }

    private void SurveyReception(RxLogRecord rx)
    {
        var station = _surveyIndex?.FinalHop(rx);
        if (station == null) return;
        var (radio, at, snr) = (rx.RadioId, rx.ReceivedAt, rx.Snr);
        Ui(() =>
        {
            if (CheckSurveyConnection() && _surveyIndex?.Find(station.Key) != null)
            {
                if (_survey.Observe(radio, station, SurveyResult.Heard, at, snr))
                {
                    _surveyDirty = true;
                    FieldReading(snr);
                }
            }
        });
    }

    private void SurveyProbe(RepeaterProbe probe) => Ui(() =>
    {
        if (!CheckSurveyConnection() || _surveyIndex?.Find(probe.PublicKeyHex) is not { } station) return;
        _surveyDirty |= _survey.Observe(probe.RadioId, station,
            probe.Replied ? SurveyResult.Reach : SurveyResult.NoReply, probe.StartedMs, probe.ToRepeater);
        if (probe.Replied && probe.ToRadio.HasValue)
            _surveyDirty |= _survey.Observe(probe.RadioId, station, SurveyResult.Heard, Time.Now(), probe.ToRadio);
    });

    partial void OnSurveyFilterChanged(int value)
    {
        if (SurveyVisible) ComposeSurvey();
    }

    private void ComposeSurvey()
    {
        if (_surveyDirty && _survey.Points.Count > 0) UnsavedSurvey = true;
        _surveyDirty = false;
        var selected = SelectedMarker?.Id;
        var markers = new List<MapMarker>();
        var points = _survey.Radio == Core.RadioId ? _survey.Points : Array.Empty<SurveyReading>();
        SurveySummary = $"{points.Count(p => p.Result == SurveyResult.Heard)} heard · " +
            $"{points.Count(p => p.Result == SurveyResult.Reach)} reach · " +
            $"{points.Count(p => p.Result == SurveyResult.NoReply)} no reply" +
            (_survey.Gaps == 0 ? "" : $" · {_survey.Gaps} gaps");
        SurveyLegend = ColourBySignal
            ? "SNR · green ≥ 0 dB · blue ≥ −8 dB · amber below −8 dB · grey unknown"
            : "H  Heard here   ·   R  Reached   ·   ?  No reply";
        foreach (var group in points.Where(p => SurveyFilter <= 0 || (int)p.Result == SurveyFilter - 1)
                     .GroupBy(p => (Lat: Math.Round(p.Position.Latitude, 4), Lon: Math.Round(p.Position.Longitude, 4))))
        {
            var latest = group.Last();
            var (badge, color) = group.Any(p => p.Result == SurveyResult.Reach) ? ("R", "#17814A") :
                group.Any(p => p.Result == SurveyResult.Heard) ? ("H", "#006EA4") : ("?", "#A15F10");
            // The label and badge must refer to the same station, even at a fixed test point.
            var reading = group.Last(p => p.Result == (badge == "R" ? SurveyResult.Reach :
                badge == "H" ? SurveyResult.Heard : SurveyResult.NoReply));
            if (ColourBySignal) color = reading.Snr switch
            {
                >= 0 => "#17814A", >= -8 => "#006EA4", null => "#657381", _ => "#A15F10"
            };
            var label = reading.Station.Name;
            var rows = group.Reverse().DistinctBy(p => (p.Station.Key, p.Result)).Take(6);
            markers.Add(new MapMarker
            {
                Id = $"survey:{group.Key.Lat},{group.Key.Lon}",
                Latitude = latest.Position.Latitude, Longitude = latest.Position.Longitude,
                Kind = MapMarkerKind.Sample, Label = label, Badge = badge, Color = color,
                Tag = new CoverageNote($"Survey · {group.Count()} readings", string.Join("\n", rows.Select(p =>
                    $"{Time.FromMs(p.AtMs).LocalDateTime:HH:mm:ss} · {p.Station.Name} · {SurveyFilters[(int)p.Result + 1]}" +
                    (p.Snr.HasValue ? $" {p.Snr:0.#} dB" : ""))), true)
            });
        }
        AddNoteMarkers(markers);
        HeatPoints = [];
        DisplayLines = [];
        Markers = markers;
        if (selected != null) SelectedMarker = markers.FirstOrDefault(m => m.Id == selected);
        _overlayPoints = markers.Select(m => (m.Latitude, m.Longitude)).ToList();
        CanFitLayers = markers.Count > 0;
    }
}
