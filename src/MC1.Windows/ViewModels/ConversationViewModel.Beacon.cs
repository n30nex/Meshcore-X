using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    private BeaconChatFeed? _feed;
    private BeaconChatFeed Feed => _feed ??= ResolveFeed(BeaconViewModel.CurrentRegion);
    private BeaconChatFeed ResolveFeed(string region) =>
        _main?.Chats.FeedFor(region) ?? new BeaconChatFeed(new BeaconService(region));
    private bool _watchingRegion;
    private Debouncer? _beaconDelay;
    private CancellationTokenSource? _beaconPending;
    private bool _hasScanned;
    private bool _rescan;
    private bool _refreshQueued;
    private Avalonia.Threading.DispatcherTimer? _beaconTimer;

    [ObservableProperty] private bool _beaconBusy;
    [ObservableProperty] private string _beaconStatus = L.T("Beacon · Checking local receptions…");
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasBeaconMatch))]
    private MessageItemViewModel? _latestBeaconMatch;
    public bool HasBeaconMatch => LatestBeaconMatch is not null;
    public string BeaconRegionLabel => Feed.Service.Region.Length == 0 ? L.T("Choose region") : Feed.Service.Region;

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
        if (_active && IsBeaconChannel && Feed.Service.Region != BeaconViewModel.CurrentRegion) ScheduleBeacon();
    });

    private void SyncBeaconRegion()
    {
        var region = BeaconViewModel.CurrentRegion;
        if (region == Feed.Service.Region) return;
        _feed = ResolveFeed(region);
        ClearBeaconResults();
        OnPropertyChanged(nameof(BeaconRegionLabel));
    }

    private void ClearBeaconResults()
    {
        CloseInspection();
        _beaconPending?.Cancel();
        _beaconTimer?.Stop();
        LatestBeaconMatch = null;
        _matchedBadges?.Clear();
        if (!_retired)
            foreach (var item in Messages) item.ReceptionBadge = ReceptionBadge.Checking;
        BeaconStatus = L.T("Beacon · Checking local receptions…");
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
        // Give the first chat frame priority, without the radio-burst debounce on
        // a new channel. Coalesce repeated notifications until the timer fires.
        if (!_hasScanned)
        {
            if (Messages.Count != 0 && _beaconTimer?.IsEnabled != true)
                ArmBeaconTimer(TimeSpan.FromMilliseconds(75), first: true);
            return;
        }
        _beaconDelay ??= new Debouncer(TimeSpan.FromMilliseconds(400), () => _ = ScanBeaconAsync(false));
        _beaconDelay.Trigger();
    }

    private void ArmBeaconTimer(TimeSpan delay, bool first = false)
    {
        if (_beaconTimer is null)
        {
            _beaconTimer = new(Avalonia.Threading.DispatcherPriority.Background);
            _beaconTimer.Tick += (_, _) =>
            {
                _beaconTimer.Stop();
                _ = ScanBeaconAsync(false);
            };
        }
        _beaconTimer.Stop();
        _beaconTimer.Interval = !first && delay < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : delay;
        _beaconTimer.Start();
    }

    // Leave the selected packet and route intact when Android pauses.
    // Resume any interrupted fetch even if the local packet has not changed.
    internal void SuspendBeacon() => StopBeacon();

    private void StopBeacon()
    {
        if (!_active || (!_open && !_coveredByReplay) || !IsBeaconChannel || Core.Messages.ScreenLocked) CloseInspection();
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
        if (Feed.Service.Region.Length == 0) await ChooseBeaconRegion();
        else await ScanBeaconAsync(true);
    }

    private async Task ScanBeaconAsync(bool force)
    {
        if (!CanScanBeacon || Channel is not { } channel) return;
        if (BeaconBusy) { _rescan = true; _refreshQueued |= force; return; }
        _hasScanned = true;
        force |= _refreshQueued;
        _refreshQueued = false;
        using var pending = _beaconPending = new CancellationTokenSource();
        var ct = pending.Token;
        BeaconBusy = true;
        _beaconTimer?.Stop();
        try
        {
            var batch = Messages.Select(m => m.Record).OfType<MC1.Core.Models.MessageRecord>().ToArray();
            var queued = QueuedCandidates();
            var local = await Task.Run(() => Core.Db.GetBeaconChatIndex(channel.RadioId, channel.Idx, batch, ct, queued, channel.Id), ct);
            ct.ThrowIfCancellationRequested();
            if (!CanScanBeacon) return;
            // Show local paths and cached receiver counts before waiting for any network traffic.
            ShowBeaconMatches(local, queued);
            if (Feed.Service.Region.Length > 0 && (local.Count > 0 || queued is { Count: > 0 }))
            {
                if (force || Feed.Delay(local.Values, DateTimeOffset.UtcNow) <= TimeSpan.Zero)
                {
                    BeaconStatus = L.T("Checking recent Beacon reports…");
                    var feed = Feed;
                    await feed.RefreshAsync(force, ct, () =>
                    {
                        if (!CanScanBeacon || feed != Feed || _beaconPending != pending) return;
                        foreach (var item in Messages)
                        {
                            if (!local.TryGetValue(item.Id, out var packet) ||
                                feed.FindSummary(packet) is not { } early) continue;
                            if (!item.ReceptionBadge.Matched || item.ReceptionBadge.Count != early.ObserverCount)
                                SetMatchedBadge(item, packet, early.ObserverCount);
                            if (item == InspectedMessage && Reception?.Matches(packet, early) != true)
                            {
                                if (_inspectionPending != null) _inspectionChanged = true;
                                else _ = OpenReception(item);
                            }
                        }
                    });
                    ct.ThrowIfCancellationRequested();
                    if (!CanScanBeacon) return;
                    // Packet detail can trail the summary. Retry it on a successful
                    // index refresh, never on every unrelated local RX event.
                    var retry = force || Reception?.MissingPacket == true;
                    ShowBeaconMatches(local, queued, retry && Feed.Error == null);
                }
                ArmBeaconTimer(Feed.Delay(local.Values, DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception)
        {
            BeaconStatus = L.T("Couldn’t read local receptions. Try refreshing Beacon.");
            if (CanScanBeacon) ArmBeaconTimer(TimeSpan.FromSeconds(90));
            foreach (var item in Messages.Where(m => m.ReceptionBadge == ReceptionBadge.Checking))
                item.ReceptionBadge = new(L.T("Unavailable"), BeaconStatus);
        }
        finally
        {
            _beaconPending = null;
            BeaconBusy = false;
            if (_rescan) { _rescan = false; ScheduleBeacon(); }
        }
    }

    private Dictionary<string, BeaconQueuedMessage>? QueuedCandidates() =>
        _logging && IsBeaconChannel && Feed.Service.Region.Length > 0 ? new() : null;

    private void ShowBeaconMatches(IReadOnlyDictionary<string, BeaconChatLocal> local,
        IReadOnlyDictionary<string, BeaconQueuedMessage>? queued, bool force = false)
    {
        BeaconChatLocal? Resolve(string id) => local.GetValueOrDefault(id) ??
            (_logging && queued != null ? Feed.ResolveQueued(queued.GetValueOrDefault(id)) : null);
        MessageItemViewModel? latest = null;
        int captured = 0, matched = 0;
        var now = DateTimeOffset.UtcNow;
        // A page can contain hundreds of identical local badges. Keep one immutable
        // translation per count and reason for this pass only, without retaining packet data.
        Dictionary<(int Count, bool Outgoing, string Reason), ReceptionBadge>? localBadges = null;
        foreach (var item in Messages)
        {
            if (Resolve(item.Id) is not { } packet)
            {
                item.SetMissingReception(_logging);
                continue;
            }
            captured++;
            if (Feed.FindSummary(packet) is { } summary)
            {
                SetMatchedBadge(item, packet, summary.ObserverCount);
                if (latest is null || item.Time >= latest.Time) latest = item;
                matched++;
            }
            else
            {
                var reason = Feed.Notice(packet, false, now);
                var count = packet.Receptions.Count;
                var key = (count, item.IsOutgoing, reason);
                localBadges ??= [];
                if (!localBadges.TryGetValue(key, out var badge))
                {
                    badge = new(L.Plural(count, "{0} local path", "{0} local paths"),
                        $"{LocalDescription(item, packet)} {reason}", LocalOnly: true, Count: count);
                    if (localBadges.Count < 64) localBadges.Add(key, badge);
                }
                item.ReceptionBadge = badge;
            }
        }
        // Rebind only when the selected packet changes. An unrelated RX or repeat must
        // preserve the inspector's scroll position, route selection and network cache.
        if (InspectedMessage is { } selected)
        {
            var evidence = Resolve(selected.Id);
            var summary = evidence == null ? null : Feed.FindSummary(evidence);
            // A cold selection can precede the first index. Only then do we know
            // whether the 1,600-entry limit shortened the recent window.
            var needsHistory = evidence != null && summary == null && Reception is { HistoryChecked: false } &&
                Feed.Service.Region.Length > 0 && Feed.Error == null && Feed.OutsideRecentIndex(evidence, now);
            if (_resumeInspection || force || needsHistory || (evidence is null ? Reception != null :
                    Reception?.Matches(evidence, summary) != true))
            {
                if (summary != null && Reception is { HasBeacon: false } waiting)
                    waiting.UpdateIndexNotice(L.T("Checking Beacon…"));
                if (_inspectionPending != null) _inspectionChanged = true;
                else _ = OpenReception(selected);
            }
            else if (evidence != null)
            {
                Reception?.UpdateIndexNotice(Feed.Notice(evidence, summary != null, now));
                Reception?.ShowIndexTime(Feed.Fetched);
            }
        }
        LatestBeaconMatch = latest;
        if (Feed.Service.Region.Length == 0)
        {
            BeaconStatus = L.T("Local only");
            return;
        }
        if (captured == 0)
        {
            BeaconStatus = Core.Settings.Current.RxLogEnabled
                ? L.T("No captures yet")
                : L.T("RX logging is off");
            return;
        }
        var state = Feed.Error is null ? "" : Feed.Error +
            (Feed.Fetched == default ? " " : L.F(" Cached {0:HH:mm}. ", Feed.Fetched.LocalDateTime));
        BeaconStatus = state + L.F("{0} of {1} matched", matched, captured);
    }

    // Share immutable badge text across rows and repeated refreshes. Keep only
    // common count combinations, never messages, paths or station identities.
    private Dictionary<(int Stations, int Local, bool Outgoing, bool Cached), ReceptionBadge>? _matchedBadges;

    private void SetMatchedBadge(MessageItemViewModel item, BeaconChatLocal packet, int count)
    {
        var key = (Stations: count, Local: packet.Receptions.Count, Outgoing: item.IsOutgoing, Cached: Feed.Error != null);
        _matchedBadges ??= [];
        if (!_matchedBadges.TryGetValue(key, out var badge))
        {
            var label = L.Plural(count, "{0} Beacon station", "{0} Beacon stations");
            badge = new(label,
                L.F("Stations reporting this packet across all regions. {0}", LocalDescription(item, packet)) +
                (key.Cached ? L.T(" Cached results. Refresh Beacon to retry.") : ""), Matched: true, Count: count);
            if (_matchedBadges.Count < 64) _matchedBadges.Add(key, badge);
        }
        item.ReceptionBadge = badge;
    }

    private static string LocalDescription(MessageItemViewModel item, BeaconChatLocal packet)
    {
        if (packet.Queued != null) return L.T("Beacon only · No local recording");
        var count = packet.Receptions.Count;
        return item.IsOutgoing
            ? L.Plural(count, "{0} verified local echo.", "{0} verified local echoes.")
            : L.Plural(count, "{0} verified local reception.", "{0} verified local receptions.");
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(InspectionOpen))]
    private MessageItemViewModel? _inspectedMessage;
    [ObservableProperty] private MessageReceptionViewModel? _reception;
    [ObservableProperty] private string? _inspectionError;
    public bool InspectionOpen => InspectedMessage != null;
    private CancellationTokenSource? _inspectionPending;
    private bool _inspectionChanged;
    private bool _resumeInspection;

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
    private Task OpenReception(MessageItemViewModel? item) => LoadReception(item);

    internal bool RestoringInspection { get; private set; }

    private Task LoadReception(MessageItemViewModel? item, bool restoring = false) => Guard(async () =>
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
        RestoringInspection = restoring;
        try { InspectedMessage = item; }
        finally { RestoringInspection = false; }
        item.IsHighlighted = true;
        InspectionError = null;
        try
        {
            // Overlap the read with chat layout. Only publish after layout and
            // input have had a turn, even if the worker finished immediately.
            var queued = QueuedCandidates();
            var channelId = Channel?.Id;
            var db = Core.Db;
            var (local, relays) = await Task.Run(() =>
            {
                var packet = db.GetBeaconChatLocal(message, queued, channelId, ct);
                ct.ThrowIfCancellationRequested();
                var candidates = restoring && packet != null
                    ? db.GetReceptionRelays(message.RadioId, packet.Receptions.SelectMany(r => r.Hops))
                    : null;
                return (packet, candidates);
            }, ct);
            if (ct.IsCancellationRequested || !Current()) return;
            if (restoring)
            {
                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { },
                    Avalonia.Threading.DispatcherPriority.Background);
                if (ct.IsCancellationRequested || !Current()) return;
            }
            if (local == null && queued != null && _logging)
                local = Feed.ResolveQueued(queued.GetValueOrDefault(message.Id));
            if (local is null)
            {
                item.SetMissingReception(_logging);
                Reception = null;
                return;
            }
            // A first click can show local results immediately. During a refresh keep
            // the current map, timeline and controls interactive while Beacon loads.
            var previous = Reception;
            var summary = Feed.FindSummary(local);
            var cached = summary != null ? Feed.RecentPacket(summary, local.ChannelHash) : null;
            var vm = new MessageReceptionViewModel(item, local, summary, Feed.Service, relays,
                deferLocal: cached != null);
            if (restoring && ReadingPosition is { Focus: { } focus } saved && saved.SelectedId == item.Id)
                vm.ResumeFocus(focus);
            vm.UpdateIndexNotice(Feed.Notice(local, summary != null, DateTimeOffset.UtcNow));
            vm.ShowIndexTime(Feed.Fetched);
            // On a warm return, publish one complete map and timeline. Cold opens
            // still expose local copies immediately, even on a slow connection.
            if (previous == null && cached == null) Reception = vm;
            // A cached report is ready to read even if observer coordinates
            // need a network refresh. The map follows when Busy clears.
            void PublishTimeline()
            {
                if (ct.IsCancellationRequested || !Current()) return;
                if (previous != null) vm.RestoreState(previous);
                Reception = vm;
            }
            await vm.LoadAsync(ct, Feed, cached, PublishTimeline);
            if (ct.IsCancellationRequested || !Current()) return;
            // Recount badges from the verified history cache without reloading this panel.
            if (vm.HistoryChecked && vm.HasBeacon) _inspectionChanged = true;
            if (previous != null && Reception != vm) vm.RestoreState(previous);
            Reception = vm;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Reception = null;
            InspectionError = L.T("Couldn’t read recordings. Try Refresh.");
        }
        finally
        {
            if (_inspectionPending == pending)
            {
                _inspectionPending = null;
                // An index or a second copy of this packet can arrive while details load.
                if (_inspectionChanged && Current() && !ct.IsCancellationRequested && InspectionError == null)
                {
                    // A matching page may have landed while local evidence was
                    // being read. Don't wait for the entire regional index.
                    if (Reception is { HasBeacon: false, MissingPacket: false } active &&
                        active.HasNewSummary(Feed))
                        _ = OpenReception(item);
                    else ScheduleBeacon();
                }
            }
        }
    }, L.T("Could not open message reception"));
}
