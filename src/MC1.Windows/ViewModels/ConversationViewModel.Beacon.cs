using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    private readonly BeaconService _beacon = new();
    private IReadOnlyDictionary<string, BeaconChannelSummary> _reports =
        new Dictionary<string, BeaconChannelSummary>();
    private DateTimeOffset _fetched;
    private DateTimeOffset _lastAttempt;
    private string? _networkError;
    private Debouncer? _beaconDelay;
    private CancellationTokenSource? _beaconPending;
    private bool _rescan;
    private Avalonia.Threading.DispatcherTimer? _beaconTimer;

    [ObservableProperty] private bool _beaconBusy;
    [ObservableProperty] private string _beaconStatus = "Beacon · Checking local receptions…";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBeaconMatch))]
    private MessageItemViewModel? _latestBeaconMatch;
    public bool HasBeaconMatch => LatestBeaconMatch is not null;

    public bool IsBeaconChannel => !_retired && Kind == ConversationKind.Channel && BeaconChatLocal.IsPublic(Channel)
        && Channel?.RadioId == Core.RadioId;
    private bool CanScanBeacon => _active && _open && IsBeaconChannel &&
        Core.Messages.AppIsForeground && !Core.Messages.ScreenLocked;

    private void ScheduleBeacon()
    {
        if (!CanScanBeacon)
        {
            StopBeacon();
            return;
        }
        _beaconDelay ??= new Debouncer(TimeSpan.FromMilliseconds(400), () => _ = ScanBeaconAsync(false));
        _beaconDelay.Trigger();
        if (_beaconTimer is null)
        {
            _beaconTimer = new() { Interval = TimeSpan.FromSeconds(90) };
            _beaconTimer.Tick += (_, _) => ScheduleBeacon();
        }
        _beaconTimer.Start();
    }

    private void StopBeacon()
    {
        _beaconTimer?.Stop();
        _beaconPending?.Cancel();
        _rescan = false;
        if (!IsBeaconChannel && Channel?.IsPublic == true)
        {
            LatestBeaconMatch = null;
            foreach (var item in Messages) item.ReceiverLabel = null;
        }
    }

    [RelayCommand] private Task RefreshBeacon() => ScanBeaconAsync(true);

    private async Task ScanBeaconAsync(bool force)
    {
        if (!CanScanBeacon || Channel is not { } channel) return;
        if (BeaconBusy) { _rescan = true; return; }
        using var pending = _beaconPending = new CancellationTokenSource();
        var ct = pending.Token;
        BeaconBusy = true;
        try
        {
            var batch = Messages.Select(m => m.Record).OfType<MC1.Core.Models.MessageRecord>().ToArray();
            var local = await Task.Run(() => Core.Db.GetBeaconChatIndex(channel.RadioId, channel.Idx, batch), ct);
            ct.ThrowIfCancellationRequested();
            if (!CanScanBeacon) return;
            // Show local paths and cached receiver counts before waiting for any network traffic.
            ShowBeaconMatches(local);
            if (local.Count > 0 && (force || DateTimeOffset.UtcNow - _lastAttempt > TimeSpan.FromSeconds(75)))
            {
                BeaconStatus = "Beacon · Checking recent YKF reports…";
                try
                {
                    var summaries = await _beacon.GetChannelIndexAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    _reports = summaries;
                    _lastAttempt = _fetched = DateTimeOffset.UtcNow;
                    _networkError = null;
                }
                catch (BeaconException e)
                {
                    ct.ThrowIfCancellationRequested();
                    _networkError = e.Message;
                    _lastAttempt = DateTimeOffset.UtcNow;
                }
                if (CanScanBeacon) ShowBeaconMatches(local);
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception) { BeaconStatus = "Could not compare the local RX log. Try refreshing Beacon."; }
        finally
        {
            _beaconPending = null;
            BeaconBusy = false;
            if (_rescan) { _rescan = false; ScheduleBeacon(); }
        }
    }

    private void ShowBeaconMatches(IReadOnlyDictionary<string, BeaconChatLocal> local)
    {
        MessageItemViewModel? latest = null;
        int captured = 0, matched = 0;
        foreach (var item in Messages)
        {
            if (!local.TryGetValue(item.Id, out var packet))
            {
                item.ReceiverLabel = null;
                continue;
            }
            captured++;
            if (FindSummary(packet) is { } summary)
            {
                item.ReceiverLabel = summary.ObserverCount == 1 ? "1 receiver" : $"{summary.ObserverCount} receivers";
                if (latest is null || item.Time >= latest.Time) latest = item;
                matched++;
            }
            else item.ReceiverLabel = "Local paths";
        }
        LatestBeaconMatch = latest;
        if (captured == 0)
        {
            BeaconStatus = Core.Settings.Current.RxLogEnabled
                ? "Beacon · No matching Public RX packets in this view"
                : "Beacon · Enable RX logging to capture Public packets";
            return;
        }
        var state = _networkError is null ? "" : _networkError +
            (_fetched == default ? " " : $" Cached {_fetched.LocalDateTime:HH:mm}. ");
        BeaconStatus = $"{state}YKF · {matched} of {captured} captures matched · up to 48 h";
    }

    // An index match needs the authenticated group packet hash and a nearby reception.
    // Never issue a packet query for a local-only ID or a guessed message.
    private BeaconChannelSummary? FindSummary(BeaconChatLocal local)
    {
        if (!_reports.TryGetValue(local.PacketHash, out var s)) return null;
        return local.Receptions.Any(r => Math.Abs((r.ReceivedAt - s.FirstHeard).TotalSeconds) <= 120) ? s : null;
    }

    [RelayCommand]
    private Task CompareBeacon(MessageItemViewModel? item) => Guard(async () =>
    {
        if (!_active || !_open || !IsBeaconChannel || item?.Record is not { } message || item.Conversation != this ||
            !Messages.Contains(item) || Core.Messages.ScreenLocked ||
            message.RadioId != Core.RadioId || message.ChannelIndex != Channel?.Idx) return;
        var local = await Task.Run(() => Core.Db.GetBeaconChatLocal(message));
        if (!_active || !_open || !IsBeaconChannel || message.RadioId != Core.RadioId ||
            !Messages.Contains(item) || item.Record?.WireTimestamp != message.WireTimestamp || Core.Messages.ScreenLocked) return;
        if (local is null)
        {
            await AppHost.Dialogs.ShowInfo("No matched packet", "This message has no unique, verified Public packet in this radio’s RX log. An outgoing message needs a captured echo. Older entries may have expired.");
            return;
        }
        var vm = new MessageReceptionViewModel(item, local, FindSummary(local), _beacon);
        using var lifetime = new CancellationTokenSource();
        var loading = vm.LoadAsync(lifetime.Token);
        try { await AppHost.Dialogs.ShowDialog(vm, "Beacon · Message reception", 850, 720); }
        finally { lifetime.Cancel(); await loading; }
    }, "Could not open message reception");
}
