using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    private BeaconService _beacon = new(Core.Settings.Current.BeaconRegion);
    private bool _watchingRegion;
    private IReadOnlyDictionary<string, BeaconChannelSummary> _reports =
        new Dictionary<string, BeaconChannelSummary>();
    private DateTimeOffset _fetched;
    private DateTimeOffset _lastAttempt;
    private string? _networkError;
    private Debouncer? _beaconDelay;
    private CancellationTokenSource? _beaconPending;
    private bool _rescan;
    private bool _refreshQueued;
    private Avalonia.Threading.DispatcherTimer? _beaconTimer;

    [ObservableProperty] private bool _beaconBusy;
    [ObservableProperty] private string _beaconStatus = "Beacon · Checking local receptions…";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBeaconMatch))]
    private MessageItemViewModel? _latestBeaconMatch;
    public bool HasBeaconMatch => LatestBeaconMatch is not null;
    private (MessageItemViewModel Item, BeaconChatLocal Packet)[] _localPairs = [];
    [ObservableProperty] private bool _hasLocalPair;
    public string BeaconRegionLabel => _beacon.Region.Length == 0 ? "Choose region" : _beacon.Region;

    // RefreshHeader validates the channel once, rather than hashing its name for every bubble.
    private bool _beaconEligible;
    public bool IsBeaconChannel => !_retired && _beaconEligible && Kind == ConversationKind.Channel
        && Channel?.RadioId == Core.RadioId;
    private bool CanScanBeacon => _active && _open && IsBeaconChannel &&
        Core.Messages.AppIsForeground && !Core.Messages.ScreenLocked;

    // A chat stays active behind Settings. Invalidate its last region immediately, even
    // if the window is in the background, and only resume HTTP once the chat is visible.
    private void OnBeaconSettingsChanged() => Ui(() =>
    {
        if (_active && IsBeaconChannel && _beacon.Region != BeaconViewModel.CurrentRegion) ScheduleBeacon();
    });

    private void SyncBeaconRegion()
    {
        var region = BeaconViewModel.CurrentRegion;
        if (region == _beacon.Region) return;
        _beacon = new BeaconService(region);
        ClearBeaconResults();
        OnPropertyChanged(nameof(BeaconRegionLabel));
    }

    private void ClearBeaconResults()
    {
        _beaconPending?.Cancel();
        _reports = new Dictionary<string, BeaconChannelSummary>();
        _lastAttempt = _fetched = default;
        _networkError = null;
        LatestBeaconMatch = null;
        _localPairs = [];
        HasLocalPair = false;
        foreach (var item in Messages) item.ReceiverLabel = null;
        BeaconStatus = "Beacon · Checking local receptions…";
    }

    private void ScheduleBeacon()
    {
        if (_active && IsBeaconChannel)
        {
            SyncBeaconRegion();
            if (!_watchingRegion)
            {
                Core.Settings.Changed += OnBeaconSettingsChanged;
                _watchingRegion = true;
            }
        }
        if (!CanScanBeacon)
        {
            StopBeacon();
            return;
        }
        _beaconDelay ??= new Debouncer(TimeSpan.FromMilliseconds(400), () => _ = ScanBeaconAsync(false));
        _beaconDelay.Trigger();
        // Local RX changes already schedule a scan. Poll only for network updates.
        if (_beacon.Region.Length == 0)
        {
            _beaconTimer?.Stop();
            return;
        }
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
        _refreshQueued = false;
        if (_watchingRegion && (!_active || !IsBeaconChannel))
        {
            Core.Settings.Changed -= OnBeaconSettingsChanged;
            _watchingRegion = false;
            // A same-key rename can make a hashtag ineligible without replacing this view.
            ClearBeaconResults();
        }
    }

    [RelayCommand]
    private async Task ChooseBeaconRegion()
    {
        if (_active && _open && IsBeaconChannel && !Core.Messages.ScreenLocked)
            await RegionPickerViewModel.ChooseAsync();
    }

    [RelayCommand]
    private async Task RefreshBeacon()
    {
        if (!CanScanBeacon) return;
        if (_beacon.Region.Length == 0) await ChooseBeaconRegion();
        else await ScanBeaconAsync(true);
    }

    private async Task ScanBeaconAsync(bool force)
    {
        if (!CanScanBeacon || Channel is not { } channel) return;
        if (BeaconBusy) { _rescan = true; _refreshQueued |= force; return; }
        force |= _refreshQueued;
        _refreshQueued = false;
        using var pending = _beaconPending = new CancellationTokenSource();
        var ct = pending.Token;
        BeaconBusy = true;
        try
        {
            var batch = Messages.Select(m => m.Record).OfType<MC1.Core.Models.MessageRecord>().ToArray();
            var local = await Task.Run(() => Core.Db.GetBeaconChatIndex(channel.RadioId, channel.Idx, batch, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (!CanScanBeacon) return;
            // Show local paths and cached receiver counts before waiting for any network traffic.
            ShowBeaconMatches(local);
            if (_beacon.Region.Length > 0 && local.Count > 0 &&
                (force || DateTimeOffset.UtcNow - _lastAttempt > TimeSpan.FromSeconds(75)))
            {
                BeaconStatus = "Checking recent Beacon reports…";
                try
                {
                    var summaries = await _beacon.GetChannelIndexAsync(ct, incremental: !force);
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
        var pairs = new List<(MessageItemViewModel, BeaconChatLocal)>();
        int captured = 0, matched = 0;
        foreach (var item in Messages)
        {
            if (!local.TryGetValue(item.Id, out var packet))
            {
                item.ReceiverLabel = null;
                continue;
            }
            captured++;
            if (packet.Receptions.Count > 1) pairs.Add((item, packet));
            if (FindSummary(packet) is { } summary)
            {
                item.ReceiverLabel = summary.ObserverCount == 1 ? "1 receiver" : $"{summary.ObserverCount} receivers";
                if (latest is null || item.Time >= latest.Time) latest = item;
                matched++;
            }
            else item.ReceiverLabel = packet.Receptions.Count > 1 ? $"Local paths · A/B ({packet.Receptions.Count})" : "Local paths";
        }
        LatestBeaconMatch = latest;
        _localPairs = pairs.ToArray();
        HasLocalPair = pairs.Count > 0;
        if (_beacon.Region.Length == 0)
        {
            BeaconStatus = "Local history only · Choose a region to compare Beacon reports";
            return;
        }
        if (captured == 0)
        {
            BeaconStatus = Core.Settings.Current.RxLogEnabled
                ? "Beacon · No matching RX packets in this chat"
                : "Beacon · Enable RX logging to capture channel packets";
            return;
        }
        var state = _networkError is null ? "" : _networkError +
            (_fetched == default ? " " : $" Cached {_fetched.LocalDateTime:HH:mm}. ");
        BeaconStatus = $"{state}{matched} of {captured} captures matched · up to 48 h";
    }

    // An index match needs the authenticated group packet hash and a nearby reception.
    // Never issue a packet query for a local-only ID or a guessed message.
    private BeaconChannelSummary? FindSummary(BeaconChatLocal local)
    {
        if (!_reports.TryGetValue(local.PacketHash, out var s)) return null;
        return local.Receptions.Any(r => Math.Abs((r.ReceivedAt - s.FirstHeard).TotalSeconds) <= 120) ? s : null;
    }

    [RelayCommand]
    private Task FindLocalPair() => Guard(async () =>
    {
        if (!_active || !_open || !IsBeaconChannel || Core.Messages.ScreenLocked) return;
        var pairs = _localPairs.OrderByDescending(p => p.Item.Time).ToArray();
        if (pairs.Length == 0) return;
        var lookup = Core.Contacts.LookupPath();
        // On demand only. Prefer two initial arrivals with adjacent, mappable relays.
        // This ranks examples, and does not verify their identities or turn estimates on.
        var best = await Task.Run(() => pairs.MaxBy(p => Services.MapLabTools.MapScore(p.Packet, lookup)));
        await CompareBeacon(best.Item);
    });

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
            await AppHost.Dialogs.ShowInfo("No matched packet", "This message has no unique, verified packet for this channel in your radio’s RX log. An outgoing message needs a captured echo. Older entries may have expired.");
            return;
        }
        SyncBeaconRegion();
        var vm = new MessageReceptionViewModel(item, local, FindSummary(local), _beacon);
        using var lifetime = new CancellationTokenSource();
        var loading = vm.LoadAsync(lifetime.Token);
        try { await AppHost.Dialogs.ShowDialog(vm, "Beacon · Message reception", 850, 720); }
        finally { lifetime.Cancel(); await loading; }
    }, "Could not open message reception");
}
