using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed record WatchChoice(ActivityStation Station, string ShortKey, string Heard);

/// <summary>Listens to existing local receptions. Only the confirmed test command sends anything.</summary>
public sealed partial class RepeaterWatchViewModel : ViewModelBase
{
    private sealed record Subscription(string Radio, string Key, RepeaterIndex Index);
    private volatile Subscription? _subscription;
    private readonly Debouncer _reload;
    private RepeaterIndex? _index;
    private IReadOnlyList<ActivityRow> _rows = [];
    private string? _radio;
    private string? _key;
    private RepeaterSignal _signal;
    private long _returnedMs;
    private bool _active, _disposed;
    private int _generation;
    private CancellationTokenSource? _test;
    private string? _baseline;

    [ObservableProperty] private bool _expanded;
    [ObservableProperty] private bool _choosing;
    [ObservableProperty] private bool _watching;
    [ObservableProperty] private string _name = L.T("Choose a repeater");
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _hint = "";
    [ObservableProperty] private IReadOnlyList<WatchChoice> _choices = [];
    [ObservableProperty] private string _lastHeard = "";
    [ObservableProperty] private string _signalText = "";
    [ObservableProperty] private bool _alertOnReturn;
    [ObservableProperty] private bool _testing;
    [ObservableProperty] private bool _ready;
    [ObservableProperty] private string _testStatus = "";
    [ObservableProperty] private string _previous = "";
    [ObservableProperty] private string _result = "";
    [ObservableProperty] private bool _threeProbes;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Bar1), nameof(Bar2), nameof(Bar3), nameof(Bar4))]
    private int _bars;

    public double Bar1 => Bars >= 1 ? 1 : .2;
    public double Bar2 => Bars >= 2 ? 1 : .2;
    public double Bar3 => Bars >= 3 ? 1 : .2;
    public double Bar4 => Bars >= 4 ? 1 : .2;

    public RepeaterWatchViewModel()
    {
        _reload = new Debouncer(TimeSpan.FromSeconds(2), Reload);
        OnData(change =>
        {
            if (change.Kind is DataKind.Radio or DataKind.Contacts or DataKind.Discovered)
                _reload.Trigger();
        });
        OnStatus(() => Ui(() =>
        {
            if (_disposed) return;
            Ready = Core.IsReady;
            if (!Ready || _radio != Core.RadioId) _test?.Cancel();
            if (_radio != Core.RadioId) Reload();
        }));
        Core.RxLog.EntryAdded += Receive;
        Track(() =>
        {
            _disposed = true;
            Core.RxLog.EntryAdded -= Receive;
            _subscription = null;
            _test?.Cancel();
        });
        Reload();
    }

    internal void Activate()
    {
        _active = true;
        Reload();
    }

    internal void Deactivate()
    {
        _active = false;
        _test?.Cancel();
    }

    // Reuse the Home snapshot and clock, including after resuming from sleep.
    internal void Update(MapSnapshot? data)
    {
        if (_radio != Core.RadioId) Reload();
        if (data == null || data.Radio != _radio) return;
        _rows = data.Activity.Rows;
        RefreshSignal();
        if (Choosing) RefreshChoices();
    }

    private void Reload()
    {
        if (_disposed) return;
        Ready = Core.IsReady;
        var radio = Core.RadioId;
        if (radio != _radio)
        {
            _generation++;
            _test?.Cancel();
            _subscription = null;
            _index = null;
            _rows = [];
            _radio = radio;
            _key = null;
            Expanded = false;
            ResetReadings();
            Apply(null);
        }
        if (radio == null) return;
        var saved = Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(radio);
        if (!Expanded && saved == null && !Watching) return;
        if (_index == null) Hint = L.T("Loading local repeaters…");
        _ = LoadAsync(radio, ++_generation);
    }

    private async Task LoadAsync(string radio, int generation)
    {
        try
        {
            var db = Core.Db;
            var index = await Task.Run(() => RepeaterIndex.Load(db, radio));
            if (_disposed || generation != _generation || Core.RadioId != radio) return;
            _index = index;
            var saved = Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(radio);
            Apply(saved?.PublicKeyHex is { Length: 64 } key ? index.Find(key) : null);
        }
        catch (Exception ex)
        {
            if (_disposed || generation != _generation) return;
            Hint = L.T("Could not load repeaters. Try opening this card again.");
            Core.Log.Warn("Repeater watch", ex.Message);
        }
    }

    private void Apply(ActivityStation? target)
    {
        if (_key != target?.Key)
        {
            _test?.Cancel();
            ResetReadings();
        }
        _key = target?.Key;
        Name = target?.Name ?? L.T("Choose a repeater");
        Watching = target != null;
        _subscription = _radio != null && _key != null && _index != null ? new(_radio, _key, _index) : null;
        if (!Watching) Choosing = Expanded;
        AlertOnReturn = _radio != null && Watching &&
            Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(_radio)?.AlertOnReturn == true;
        RefreshSignal();
        if (Choosing) RefreshChoices();
    }

    private void ResetReadings()
    {
        _signal = default;
        _returnedMs = 0;
        _baseline = null;
        ThreeProbes = false;
        Result = TestStatus = Previous = Filter = "";
        Choices = [];
    }

    partial void OnExpandedChanged(bool value)
    {
        if (!value) _test?.Cancel();
        Choosing = value && !Watching;
        if (value) Reload();
    }

    partial void OnChoosingChanged(bool value)
    {
        if (value) RefreshChoices();
    }

    partial void OnFilterChanged(string value) => RefreshChoices();

    private void RefreshChoices()
    {
        if (_index == null || !Choosing) return;
        var query = Filter.Trim();
        var recent = _rows.Where(r => r.A != null).ToDictionary(r => r.Station.Key, r => r.A!.LastMs);
        var choices = _index.Repeaters.Where(r => r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => recent.GetValueOrDefault(r.Key)).ThenBy(r => r.Name).Take(6)
            .Select(r => new WatchChoice(r, r.Key[..8], recent.TryGetValue(r.Key, out var heard)
                ? Formatters.AgoMs(heard) : "")).ToArray();
        if (!Choices.SequenceEqual(choices)) Choices = choices;
        Hint = choices.Length != 0 ? "" : query.Length == 0 ? L.T("No local repeaters yet.") : L.T("No matching repeater.");
    }

    [RelayCommand] private void Toggle() => Expanded = !Expanded;
    [RelayCommand] private void Change() { Filter = ""; Choosing = !Choosing; }

    [RelayCommand]
    private void Select(WatchChoice choice)
    {
        if (Testing || _radio != Core.RadioId || _index?.Find(choice.Station.Key) is not { } target) return;
        if (!Save(new(target.Key, target.Key == _key && AlertOnReturn))) return;
        Choosing = false;
        Apply(target);
    }

    [RelayCommand]
    private void Clear()
    {
        if (Testing || !Save(null)) return;
        Expanded = false;
        Apply(null);
    }

    [RelayCommand]
    private void ToggleAlerts()
    {
        if (_key != null && Save(new(_key, !AlertOnReturn))) AlertOnReturn = !AlertOnReturn;
    }

    internal async Task<bool> SetFromProfileAsync(string radio, string key, bool enable)
    {
        if (_disposed || Testing || radio != Core.RadioId) return false;
        if (_radio != radio) Reload();
        var index = await Task.Run(() => RepeaterIndex.Load(Core.Db, radio));
        if (_disposed || Testing || radio != _radio || radio != Core.RadioId || Core.Messages.ScreenLocked ||
            index.Find(key) is not { } station) return false;
        var previous = Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(radio)?.PublicKeyHex;
        if (enable && previous != null && previous != key &&
            !await AppHost.Dialogs.Confirm("Change repeater watch?", $"Watch {station.Name} instead of the current repeater? Its return alert will be off.", "Change")) return false;
        if (_disposed || Testing || radio != _radio || radio != Core.RadioId || Core.Messages.ScreenLocked ||
            previous != Core.Settings.Current.RepeaterWatches?.GetValueOrDefault(radio)?.PublicKeyHex ||
            (enable ? previous == key : previous != key)) return false;
        if (!Save(enable ? new(key, false) : null)) return false;
        _generation++;
        _index = index;
        Choosing = false;
        Apply(enable ? station : null);
        return true;
    }

    private bool Save(RepeaterWatchPreference? preference)
    {
        if (_radio is not { } radio || radio != Core.RadioId) return false;
        var settings = Core.Settings.Current;
        var previous = settings.RepeaterWatches;
        var next = new Dictionary<string, RepeaterWatchPreference>(previous ?? []);
        if (preference == null) next.Remove(radio);
        else next[radio] = preference;
        try
        {
            Core.Settings.Update(s => s.RepeaterWatches = next);
            return true;
        }
        catch (Exception ex)
        {
            settings.RepeaterWatches = previous;
            Core.Log.Warn("Repeater watch", ex.Message);
            AppHost.Main?.ShowToast("Repeater watch", "Could not save the watch setting.");
            return false;
        }
    }

    // Pre-filter on the receive thread. Idle watches never schedule work for unrelated traffic.
    private void Receive(RxLogRecord rx)
    {
        if (_subscription is not { } watch || rx.RadioId != watch.Radio || watch.Index.FinalHop(rx)?.Key != watch.Key) return;
        var reading = new RepeaterSignal(rx.ReceivedAt, rx.Snr);
        var live = Core.LiveAlertsEnabled(rx.RadioId);
        Ui(() =>
        {
            if (_disposed || _radio != watch.Radio || _radio != Core.RadioId || _key != watch.Key) return;
            if (reading.LastMs <= _signal.LastMs) return;
            if (_signal.ReturnedAt(reading.LastMs))
            {
                _returnedMs = reading.LastMs;
                if (live && AlertOnReturn) Core.NotifyWatchReturn(watch.Radio, watch.Key, Name);
            }
            _signal = reading;
            if (_active) RefreshSignal();
        });
    }

    private void RefreshSignal()
    {
        if (!Watching) { Bars = 0; SignalText = LastHeard = ""; return; }
        var now = Time.Now();
        if (_rows.FirstOrDefault(r => r.Station.Key == _key)?.A is { } counts &&
            counts.LastMs > _signal.LastMs && counts.LastMs <= now)
            _signal = new(counts.LastMs, counts.LastSnr);
        Bars = _signal.Bars(now);
        LastHeard = _signal.LastMs <= 0 || _signal.LastMs > now ? "Waiting for local traffic" :
            (_signal.Quiet(now) ? L.T("Quiet · ") : now - _returnedMs < 120_000 ? L.T("Heard again · ") : L.T("Heard ")) +
            Formatters.AgoMs(_signal.LastMs);
        SignalText = Bars > 0 ? L.F("Into your radio  {0} SNR", Db(_signal.Snr)) : L.T("No recent signal reading");
    }

    private static string Db(double? value) => value is double v ? $"{v:+0.##;-0.##;0} dB" : "—";

    [RelayCommand] private void Stop() => _test?.Cancel();

    [RelayCommand]
    private async Task Start()
    {
        if (!_active || Testing || !Expanded || Choosing || !Core.IsReady || _radio != Core.RadioId ||
            _radio is not { } radio || _key is not { } key) return;
        var budget = ThreeProbes ? 3 : 1;
        var session = Core.Session;
        using var source = new CancellationTokenSource();
        _test = source;
        Testing = true;
        try
        {
            var request = budget == 1 ? "one direct trace" : "three direct traces at least 15 seconds apart";
            if (!await AppHost.Dialogs.Confirm("Two-way test", $"Send {request} to {Name} ({key[..8]})? This uses radio airtime.", "Start")) return;
            source.Token.ThrowIfCancellationRequested();
            Previous = _baseline == null ? "" : "Previous · " + _baseline;
            Result = "";
            var readings = new List<RepeaterProbe>(budget);
            for (var i = 0; i < budget; i++)
            {
                source.Token.ThrowIfCancellationRequested();
                if (!_active || _disposed || Core.Session != session || !Core.IsReady || Core.RadioId != radio || _key != key)
                    throw new OperationCanceledException();
                TestStatus = $"Waiting for reply · {i + 1} of {budget}";
                var probe = await Core.RunRepeaterProbeAsync(radio, key, source.Token);
                source.Token.ThrowIfCancellationRequested();
                readings.Add(probe);
                var replies = readings.Where(p => p.Replied).ToList();
                Result = $"{replies.Count} {(replies.Count == 1 ? "reply" : "replies")} · {readings.Count - replies.Count} missed";
                if (replies.Count > 0)
                    Result += $"\nAt repeater  {Db(replies.Average(p => p.ToRepeater))} SNR" +
                              $"\nAt your radio  {Db(replies.Average(p => p.ToRadio))} SNR";
                if (i + 1 == budget) break;
                TestStatus = "Next trace in 15 s";
                await Task.Delay(TimeSpan.FromSeconds(MeshApp.ProbeSpacingSeconds), source.Token);
            }
            TestStatus = $"Finished at {DateTime.Now:t}" + (readings.Count(p => p.Replied) > 1 ? " · Mean signal" : "");
            _baseline = Result;
        }
        catch (OperationCanceledException)
        {
            if (_key == key && _radio == radio) TestStatus = "Stopped";
        }
        catch (Exception ex)
        {
            if (_key == key && _radio == radio) TestStatus = ex.Message;
        }
        finally
        {
            _test = null;
            Testing = false;
        }
    }
}
