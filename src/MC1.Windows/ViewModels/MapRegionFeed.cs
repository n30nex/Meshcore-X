using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

/// <summary>Share the current public sample between Home and the map, only while requested.
/// A region change invalidates both a cached result and any in-flight request.</summary>
public sealed partial class MapRegionFeed : ObservableObject
{
    private CancellationTokenSource? _request;
    private DateTimeOffset? _checked;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(5) };
    internal bool IsRunning => _clock.IsEnabled;
    private Action? _updated;

    public MapRegionFeed() => _clock.Tick += (_, _) => Load();

    [ObservableProperty] private string _region = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _recent = "—";
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _busy;
    public IReadOnlyList<RegionalRepeater> Rows { get; private set; } = [];

    internal void Start(Action? updated = null)
    {
        _updated = updated;
        if (IsRunning) return;
        AppHost.Core.Settings.Changed += SettingsChanged;
        _clock.Start();
        Load();
    }

    internal void Stop()
    {
        _clock.Stop();
        AppHost.Core.Settings.Changed -= SettingsChanged;
        _request?.Cancel();
        _request = null;
        _updated = null;
        Busy = false;
    }

    private void SettingsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (IsRunning && Region != BeaconViewModel.CurrentRegion) Load();
    });

    [RelayCommand] private void Refresh() => Load(force: true);

    private void Load(bool force = false)
    {
        if (!IsRunning) return;
        var code = BeaconViewModel.CurrentRegion;
        Enabled = code.Length > 0 && !TileService.Instance.OfflineOnly;
        if (Region != code || !Enabled)
        {
            _request?.Cancel();
            _request = null;
            Busy = false;
            Region = code;
            Rows = [];
            Recent = "—";
            _checked = null;
            _updated?.Invoke();
        }
        if (!Enabled)
        {
            Summary = code.Length == 0 ? "Choose a Beacon region to see public activity." : "Offline mode";
            return;
        }
        if (Busy || (!force && _checked > DateTimeOffset.UtcNow.AddMinutes(-5))) return;
        Busy = true;
        Summary = $"Checking {code} on Beacon…";
        _request = new CancellationTokenSource();
        _ = FetchAsync(code, _request);
    }

    private async Task FetchAsync(string code, CancellationTokenSource request)
    {
        try
        {
            var rows = await new BeaconService(code).GetRegionalRepeatersAsync(request.Token);
            if (request.IsCancellationRequested || code != BeaconViewModel.CurrentRegion) return;
            var now = DateTimeOffset.UtcNow;
            _checked = now;
            Rows = rows.Select(n => new RegionalRepeater(n, now)).ToArray();
            Recent = Rows.Count(r => r.Recent).ToString("N0");
            Summary = $"{Rows.Count:N0} listed · {Rows.Count(r => r.Marker != null):N0} mapped · {now.LocalDateTime:t}";
            _updated?.Invoke();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested || code != BeaconViewModel.CurrentRegion) return;
            AppHost.Core.Log.Warn("Regional map", ex.Message);
            Summary = _checked is { } last ? $"Beacon unavailable · Last checked {last.LocalDateTime:g}" : "Beacon unavailable. Try refreshing.";
        }
        finally
        {
            if (_request == request)
            {
                Busy = false;
                _request = null;
            }
            request.Dispose();
        }
    }
}
