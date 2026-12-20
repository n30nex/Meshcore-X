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
        CloseInspection();
        _beaconPending?.Cancel();
        _reports = new Dictionary<string, BeaconChannelSummary>();
        _lastAttempt = _fetched = default;
        _networkError = null;
        LatestBeaconMatch = null;
        _localPairs = [];
        HasLocalPair = false;
        foreach (var item in Messages) item.ReceptionBadge = ReceptionBadge.Checking;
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

    // Leave the selected packet and comparison intact when Android pauses.
    // Resume any interrupted fetch even if the local packet has not changed.
    internal void SuspendBeacon() => StopBeacon();

    private void StopBeacon()
    {
        if (!_active || !_open || !IsBeaconChannel || Core.Messages.ScreenLocked) CloseInspection();
        else if (_inspectionPending is { } pending)
        {
            _resumeInspection = true;
            _inspectionPending = null;
            pending.Cancel();
        }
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
                if (CanScanBeacon) ShowBeaconMatches(local, force);
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception)
        {
            BeaconStatus = "Could not compare the local RX log. Try refreshing Beacon.";
            foreach (var item in Messages.Where(m => m.ReceptionBadge == ReceptionBadge.Checking))
                item.ReceptionBadge = new("Unavailable", BeaconStatus);
        }
        finally
        {
            _beaconPending = null;
            BeaconBusy = false;
            if (_rescan) { _rescan = false; ScheduleBeacon(); }
        }
    }

    private void ShowBeaconMatches(IReadOnlyDictionary<string, BeaconChatLocal> local, bool force = false)
    {
        MessageItemViewModel? latest = null;
        var pairs = new List<(MessageItemViewModel, BeaconChatLocal)>();
        int captured = 0, matched = 0;
        foreach (var item in Messages)
        {
            if (!local.TryGetValue(item.Id, out var packet))
            {
                item.SetMissingReception(_logging);
                continue;
            }
            captured++;
            if (packet.Receptions.Count > 1) pairs.Add((item, packet));
            if (FindSummary(packet) is { } summary)
            {
                var count = summary.ObserverCount;
                var label = count == 1 ? "1 Beacon station" : $"{count} Beacon stations";
                item.ReceptionBadge = new(label,
                    $"Beacon reporting stations across all regions, not read receipts. {LocalDescription(item, packet)}" +
                    (_networkError == null ? "" : " Cached results. Refresh Beacon to retry."), Matched: true, Count: count);
                if (latest is null || item.Time >= latest.Time) latest = item;
                matched++;
            }
            else
            {
                var reason = _beacon.Region.Length == 0 ? "Choose a region to compare with Beacon."
                    : _networkError ?? (_fetched == default ? "Checking Beacon…" : $"No match in recent {_beacon.Region} reports.");
                item.ReceptionBadge = new(packet.Receptions.Count == 1 ? "1 local path" : $"{packet.Receptions.Count} local paths",
                    $"{LocalDescription(item, packet)} {reason}", LocalOnly: true, Count: packet.Receptions.Count);
            }
        }
        // Rebind only when the selected packet changes. An unrelated RX or repeat must
        // preserve the inspector's scroll position, comparison choices and network cache.
        if (InspectedMessage is { } selected)
        {
            var evidence = local.GetValueOrDefault(selected.Id);
            if (_resumeInspection || force || (evidence is null ? Reception != null :
                    Reception?.Matches(evidence, FindSummary(evidence)) != true))
            {
                if (_inspectionPending != null) _inspectionChanged = true;
                else _ = CompareBeacon(selected);
            }
        }
        LatestBeaconMatch = latest;
        _localPairs = pairs.ToArray();
        HasLocalPair = pairs.Count > 0;
        if (_beacon.Region.Length == 0)
        {
            BeaconStatus = "Local only";
            return;
        }
        if (captured == 0)
        {
            BeaconStatus = Core.Settings.Current.RxLogEnabled
                ? "No captures yet"
                : "RX logging is off";
            return;
        }
        var state = _networkError is null ? "" : _networkError +
            (_fetched == default ? " " : $" Cached {_fetched.LocalDateTime:HH:mm}. ");
        BeaconStatus = $"{state}{matched} of {captured} matched";
    }

    private static string LocalDescription(MessageItemViewModel item, BeaconChatLocal packet)
    {
        var count = packet.Receptions.Count;
        var kind = item.IsOutgoing ? (count == 1 ? "echo" : "echoes") : (count == 1 ? "reception" : "receptions");
        return $"{count} verified local {kind}.";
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
        await InspectMessage(best.Item, InspectionAction.Compare);
    });

    [ObservableProperty, NotifyPropertyChangedFor(nameof(InspectionOpen))]
    private MessageItemViewModel? _inspectedMessage;
    [ObservableProperty] private MessageReceptionViewModel? _reception;
    [ObservableProperty] private string? _inspectionError;
    public bool InspectionOpen => InspectedMessage != null;
    private CancellationTokenSource? _inspectionPending;
    private bool _inspectionChanged;
    private bool _resumeInspection;
    private enum InspectionAction { Paths, Compare, Replay, Repeaters, Export }

    [RelayCommand]
    private void CloseInspection()
    {
        _resumeInspection = false;
        _inspectionPending?.Cancel();
        _inspectionPending = null;
        if (InspectedMessage is { } item) item.IsHighlighted = false;
        InspectedMessage = null;
        Reception = null;
        InspectionError = null;
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task CompareBeacon(MessageItemViewModel? item) => InspectMessage(item, InspectionAction.Paths);

    [RelayCommand]
    private Task ComparePaths(MessageItemViewModel item) => InspectMessage(item, InspectionAction.Compare);

    [RelayCommand]
    private Task ReplayMessage(MessageItemViewModel item) => InspectMessage(item, InspectionAction.Replay);

    [RelayCommand]
    private Task InspectRepeaters(MessageItemViewModel item) => InspectMessage(item, InspectionAction.Repeaters);

    [RelayCommand]
    private Task PreviewExport(MessageItemViewModel item) => InspectMessage(item, InspectionAction.Export);

    private Task InspectMessage(MessageItemViewModel? item, InspectionAction action) => Guard(async () =>
    {
        if (item?.Record is not { ContactId: null } message || item.Conversation != this) return;
        bool Current() => CanScanBeacon && message.RadioId == Core.RadioId && message.ChannelIndex == Channel?.Idx &&
            Messages.Contains(item) && item.Record?.WireTimestamp == message.WireTimestamp;
        if (!Current()) return;
        SyncBeaconRegion();
        ClearSearchMatch();
        if (InspectedMessage != item) CloseInspection();
        _inspectionPending?.Cancel();
        _resumeInspection = false;
        _inspectionChanged = false;
        using var pending = _inspectionPending = new CancellationTokenSource();
        var ct = pending.Token;
        InspectedMessage = item;
        item.IsHighlighted = true;
        InspectionError = null;
        try
        {
            var local = await Task.Run(() => Core.Db.GetBeaconChatLocal(message), ct);
            if (ct.IsCancellationRequested || !Current()) return;
            if (local is null)
            {
                item.SetMissingReception(_logging);
                Reception = null;
                return;
            }
            // A first click can show local results immediately. During a refresh keep
            // the current map, timeline and controls interactive while Beacon loads.
            var previous = Reception;
            var compare = action is InspectionAction.Compare or InspectionAction.Export;
            var vm = new MessageReceptionViewModel(item, local, FindSummary(local), _beacon) { Comparing = compare };
            if (previous == null) Reception = vm;
            await vm.LoadAsync(ct);
            if (ct.IsCancellationRequested || !Current()) return;
            if (previous != null)
            {
                vm.RestoreState(previous, compare);
                Reception = vm;
            }
            if (action == InspectionAction.Replay) await vm.ReplayCommand.ExecuteAsync(null);
            if (action == InspectionAction.Repeaters) await vm.RepeatersCommand.ExecuteAsync(null);
            if (action == InspectionAction.Export) await vm.ExportCommand.ExecuteAsync(null);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Reception = null;
            InspectionError = "Couldn’t read recordings. Try Refresh.";
        }
        finally
        {
            if (_inspectionPending == pending)
            {
                _inspectionPending = null;
                // An index or a second copy of this packet can arrive while details load.
                if (_inspectionChanged && Current() && !ct.IsCancellationRequested && InspectionError == null)
                    _beaconDelay?.Trigger();
            }
        }
    }, "Could not open message reception");
}
