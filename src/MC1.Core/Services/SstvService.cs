using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Core.Services;

public sealed record ReceivedPicture(SstvUpdate Result, DateTimeOffset At, byte Path, double Snr, bool Private = false);

/// <summary>Shares the ordinary XCAN inbox. No second reader, broadcaster or relay.</summary>
public sealed partial class SstvService(MeshApp app)
{
    private readonly object _lock = new();
    private MeshCoreSession? _source;
    private string? _owner;
    private SstvReceiver _receiver = new();
    private readonly List<ReceivedPicture> _recent = [];
    private SstvUpdate? _progress;
    private int _busy;
    private long _activity, _lastSubmission;
    private async Task WaitForGapAsync(TimeSpan interval, CancellationToken ct)
    {
        long previous = Volatile.Read(ref _lastSubmission);
        if (previous == 0) return;
        double left = interval.TotalMilliseconds - (Environment.TickCount64 - previous);
        if (left > 0) await Task.Delay(TimeSpan.FromMilliseconds(left), ct).ConfigureAwait(false);
    }

    internal void HeardTraffic() => Interlocked.Exchange(ref _activity, Environment.TickCount64);
    public TimeSpan Airtime => app.SelfInfo is { } info
        ? SstvWire.Airtime(info.RadioSpreadingFactor, info.RadioBandwidth, info.RadioCodingRate)
        : TimeSpan.FromSeconds(3);

    // A busy receiver may stretch the minimum transmission gap but can never shorten it.
    internal async Task WaitForQuietAsync(TimeSpan gap, CancellationToken ct, IProgress<bool>? waiting = null)
    {
        long start = Environment.TickCount64;
        bool notified = false;
        try
        {
            while (Volatile.Read(ref _activity) is var last && last != 0)
            {
                ct.ThrowIfCancellationRequested();
                var now = Environment.TickCount64;
                var remaining = Math.Min(gap.TotalMilliseconds, 2 * Airtime.TotalMilliseconds) - (now - last);
                if (remaining <= 0) break;
                if (now - start > Math.Max(30000, gap.TotalMilliseconds * 3))
                    throw new InvalidOperationException(L.T("The channel is busy. Try again later."));
                if (!notified) { waiting?.Report(true); notified = true; }
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(5, remaining)), ct).ConfigureAwait(false);
            }
        }
        finally { if (notified) waiting?.Report(false); }
    }

    public event Action? Changed;
    // The monitor never transmits. Only a current, opted-in sender can
    // turn a validated request into a bounded repair batch.
    public event Action<MeshCoreSession, byte, SstvRepairRequest>? RepairRequested;
    public SstvUpdate[] Incomplete()
    {
        lock (_lock)
            return app.Session == _source && _owner == app.RadioId ? _receiver.Incomplete(DateTimeOffset.UtcNow) : [];
    }
    public (ReceivedPicture[] Recent, SstvUpdate? Progress) Snapshot()
    {
        lock (_lock)
        {
            if (_owner != app.RadioId) return ([], null);
            var state = _receiver.Latest(DateTimeOffset.UtcNow) ?? (_progress is { Invalid: true } ? _progress : null);
            return ([.. _recent], app.Session == _source ? state : null);
        }
    }

    internal void EndSession()
    {
        lock (_lock) { ResetLocked(); }
    }

    public void Clear(bool? privateOnly = null)
    {
        lock (_lock)
        {
            _recent.RemoveAll(item => privateOnly == null || item.Private == privateOnly);
            if (privateOnly != true) { ResetRepairsLocked(); _receiver = new(); _progress = null; SaveLocked(); }
        }
        Changed?.Invoke();
    }

    public ChannelInfo? CurrentChannel()
    {
        var records = app.Channels.GetAll().Where(c => SstvWire.IsCandidate(c.Name, c.Secret)).Take(2).ToArray();
        return records is [var c] && SstvWire.IsChannel(c.Name, c.Secret)
            ? new ChannelInfo(checked((byte)c.Idx), c.Name, c.Secret) : null;
    }

    internal void Receive(MeshCoreSession session, ChannelDatagram packet)
    {
        if (packet.DataType != SstvWire.DataType || !packet.Data.AsSpan().StartsWith("MCB\x01"u8) ||
            session != app.Session || app.RadioId is not { } owner ||
            CurrentChannel()?.Index != packet.ChannelIndex) return;
        if (packet.Data.Length > 12 && packet.Data[12] == 8)
        {
            if (SstvRepairRequest.Parse(packet.Data) is { } request && (packet.PathLength == 255) == (request.Scope == 0))
            {
                HandleRequest(session, packet.ChannelIndex, request);
                RepairRequested?.Invoke(session, packet.ChannelIndex, request);
            }
            return;
        }
        var now = DateTimeOffset.UtcNow;
        bool complete = false;
        lock (_lock)
        {
            if (session != app.Session || app.RadioId != owner) return;
            OpenLocked(owner, packet.ChannelIndex);
            var progress = _receiver.Push(packet.Data, now, packet.PathLength);
            if (progress == null) return;
            _progress = progress;
            if (progress.Image != null)
            {
                complete = true;
                _recent.Insert(0, new(progress, now, packet.PathLength, packet.Snr));
                if (_recent.Count > HistoryLimit) _recent.RemoveAt(HistoryLimit);
            }
            SaveLocked();
        }
        Changed?.Invoke();
        if (complete && app.Settings.Current.NotifySstv && app.Settings.Current.AllowsAlerts() && session == app.Session &&
            !app.Messages.ScreenLocked)
            app.Notifier.ShowInfo("SSTV", L.T("A picture arrived on #sstv."));
    }

    public TimeSpan Interval => app.SelfInfo is { } info
        ? SstvWire.Interval(info.RadioSpreadingFactor, info.RadioBandwidth, info.RadioCodingRate)
        : TimeSpan.FromSeconds(30);

    private void Check(MeshCoreSession session, CancellationToken ct, PrivatePacketMode mode = PrivatePacketMode.Binary)
    {
        ct.ThrowIfCancellationRequested();
        if (!app.IsReady || session != app.Session) throw new InvalidOperationException(L.T("Companion disconnected. Reconnect and try again."));
        if (session.DeviceCapabilities is not { } caps || caps.FirmwareVersion < mode.MinimumProtocol())
            throw new InvalidOperationException(mode == PrivatePacketMode.Short
                ? L.T("Short requires a companion with regional scope support (protocol 8 or later).")
                : L.T("Connect a binary-capable companion (protocol 11 or later)."));
    }

    private async Task<(ChannelInfo? Channel, ChannelInfo? Free)> InspectAsync(MeshCoreSession session, CancellationToken ct,
        PrivatePacketMode mode = PrivatePacketMode.Binary)
    {
        Check(session, ct, mode);
        int count = session.DeviceCapabilities!.MaxChannels;
        if (count is < 1 or > 256) throw new InvalidOperationException(L.T("Could not verify radio channels."));
        var (slots, missing) = await session.GetChannelsAsync(Enumerable.Range(0, count).Select(n => (byte)n).ToArray(), ct)
            .ConfigureAwait(false);
        Check(session, ct, mode);
        if (missing.Count != 0 || slots.Select(c => c.Index).Distinct().Count() != count)
            throw new InvalidOperationException(L.T("Could not verify radio channels."));
        var matches = slots.Where(s => SstvWire.IsCandidate(s.Name, s.Secret)).ToArray();
        if (matches.Length > 1 || matches.Any(s => !SstvWire.IsChannel(s.Name, s.Secret)))
            throw new InvalidOperationException(L.T("Check for a duplicate, renamed or mismatched #sstv channel."));
        var reserved = app.Channels.GetAll().Select(ch => ch.Idx).ToHashSet();
        return (matches.SingleOrDefault(), slots.OrderBy(c => c.Index).FirstOrDefault(c => c.Index != 0 && !c.IsConfigured && !reserved.Contains(c.Index)));
    }

    public async Task JoinAsync(MeshCoreSession session, CancellationToken ct, PrivatePacketMode mode = PrivatePacketMode.Binary)
    {
        var (existing, vacant) = await InspectAsync(session, ct, mode).ConfigureAwait(false);
        if (existing == null)
        {
            if (vacant == null) throw new InvalidOperationException(L.T("No empty channel slot. Free a slot first."));
            var key = new FloodScope.ChannelName(SstvWire.Channel).ScopeKey();
            await session.AddChannelIfEmptyAsync(new(vacant.Index, SstvWire.Channel, key), ct).ConfigureAwait(false);
        }
        Check(session, ct, mode);
        await app.Channels.SyncAsync(ct).ConfigureAwait(false);
        if (CurrentChannel() == null) throw new InvalidOperationException(L.T("Could not verify radio channels."));
        LoadChannel();
    }

    public Task SendAsync(MeshCoreSession session, SstvPicture picture, string region, TimeSpan interval,
        IProgress<int> progress, CancellationToken ct, PictureRoute route = PictureRoute.Regional, IProgress<bool>? waiting = null,
        bool autoRepair = false, SstvRadioSettings? approved = null)
    {
        bool first = !picture.Transmitted;
        return SendBatchAsync(session, null, () =>
        {
            if (first) { lock (_lock) ResetRepairsLocked(); }
            return picture.ReserveBatch();
        }, region, interval, progress, ct, route, waiting, enable: first && autoRepair ? picture : null, approved: approved);
    }

    public TimeSpan RequestWait(SstvUpdate state, DateTimeOffset now)
    {
        lock (_lock) return _receiver.RequestWait(state, now, Interval);
    }

    public Task<int> RequestMissingAsync(MeshCoreSession session, string id, byte channel, PictureRoute route, string region, CancellationToken ct)
    {
        SstvUpdate? reserved = null;
        IReadOnlyList<byte[]> Request()
        {
            // Recompute after discovery and pacing. A picture can finish or
            // expire while the user is asking for its missing packets.
            lock (_lock)
            {
                var frame = _receiver.ReserveRequest(id, route, region, Interval, DateTimeOffset.UtcNow);
                if (frame == null) return [];
                reserved = _receiver.Incomplete(DateTimeOffset.UtcNow).SingleOrDefault(x => x.Id == id);
                SaveLocked();
                return [frame];
            }
        }
        bool StillPending()
        {
            lock (_lock)
                return reserved != null && _receiver.Incomplete(DateTimeOffset.UtcNow).Any(x => ReferenceEquals(x, reserved));
        }
        return SendBatchAsync(session, channel, Request, region, Interval, null, ct, route, null, authorize: StillPending);
    }

    private async Task<int> SendBatchAsync(MeshCoreSession session, byte? requiredSlot, Func<IReadOnlyList<byte[]>> reserve,
        string region, TimeSpan interval, IProgress<int>? progress, CancellationToken ct, PictureRoute route,
        IProgress<bool>? waiting, DateTimeOffset? deadline = null, SstvPicture? enable = null,
        SstvRadioSettings? approved = null, Func<bool>? authorize = null)
    {
        var original = approved ?? RadioSettings ?? throw new InvalidOperationException(L.T("Companion disconnected. Reconnect and try again."));
        FloodScope.Region? scope = route switch
        {
            PictureRoute.Regional => new FloodScope.Region(SstvWire.Region(region)),
            PictureRoute.Nearby => null,
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException(L.T("A picture is already sending."));
        try
        {
            var (slot, _) = await InspectAsync(session, ct).ConfigureAwait(false);
            if (slot == null || slot.Index != CurrentChannel()?.Index || requiredSlot is { } required && slot.Index != required)
                throw new InvalidOperationException(L.T("Could not verify radio channels."));
            if (original != RadioSettings || interval != Interval) throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
            bool Allowed() => !ct.IsCancellationRequested && app.Session == session && app.IsReady &&
                original == RadioSettings && !app.Messages.ScreenLocked && CurrentChannel()?.Index == slot.Index &&
                (!deadline.HasValue || DateTimeOffset.UtcNow < deadline.Value) && (authorize?.Invoke() ?? true);
            int count = 0;
            IReadOnlyList<byte[]>? frames = null;
            while (true)
            {
                await WaitForGapAsync(interval, ct).ConfigureAwait(false);
                await WaitForQuietAsync(interval, ct, waiting).ConfigureAwait(false);
                Check(session, ct);
                if (app.Messages.ScreenLocked) throw new OperationCanceledException();
                if (original != RadioSettings || interval != Interval || CurrentChannel()?.Index != slot.Index)
                    throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
                if (deadline is { } end && DateTimeOffset.UtcNow >= end) return count;
                frames ??= reserve();
                if (count >= frames.Count) return count;
                await app.Channels.SendPictureFrameAsync(session, slot, scope, frames[count], ct, route == PictureRoute.Nearby, authorize: Allowed).ConfigureAwait(false);
                Volatile.Write(ref _lastSubmission, Environment.TickCount64);
                count++;
                progress?.Report(count);
                if (count != frames.Count) continue;
                if (enable != null)
                {
                    lock (_lock)
                    {
                        if (Allowed() && app.RadioId is { } owner)
                        {
                            ResetRepairsLocked();
                            _listener = new(session, slot.Index, owner, route, region, interval, original,
                                new SstvRepairOffer(enable, route, region, DateTimeOffset.UtcNow));
                            _listener.Expiry = new Timer(Expire, _listener, SstvReceiver.Lifetime, Timeout.InfiniteTimeSpan);
                        }
                    }
                    Changed?.Invoke();
                }
                return count;
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }
}
