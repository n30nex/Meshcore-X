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

    public void Clear()
    {
        lock (_lock) { _receiver = new(); _recent.Clear(); _progress = null; SaveLocked(); }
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
        var now = DateTimeOffset.UtcNow;
        bool complete = false;
        lock (_lock)
        {
            if (session != app.Session || app.RadioId != owner) return;
            OpenLocked(owner, packet.ChannelIndex);
            var progress = _receiver.Push(packet.Data, now);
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

    private void Check(MeshCoreSession session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!app.IsReady || session != app.Session || session.DeviceCapabilities is not { FirmwareVersion: >= 11 })
            throw new InvalidOperationException(L.T("Connect a binary-capable companion (protocol 11 or later)."));
    }

    private async Task<(ChannelInfo? Channel, ChannelInfo? Free)> InspectAsync(MeshCoreSession session, CancellationToken ct)
    {
        Check(session, ct);
        int count = session.DeviceCapabilities!.MaxChannels;
        if (count is < 1 or > 256) throw new InvalidOperationException(L.T("Could not verify radio channels."));
        var (slots, missing) = await session.GetChannelsAsync(Enumerable.Range(0, count).Select(n => (byte)n).ToArray(), ct)
            .ConfigureAwait(false);
        Check(session, ct);
        if (missing.Count != 0 || slots.Select(c => c.Index).Distinct().Count() != count)
            throw new InvalidOperationException(L.T("Could not verify radio channels."));
        var matches = slots.Where(s => SstvWire.IsCandidate(s.Name, s.Secret)).ToArray();
        if (matches.Length > 1 || matches.Any(s => !SstvWire.IsChannel(s.Name, s.Secret)))
            throw new InvalidOperationException(L.T("Check for a duplicate, renamed or mismatched #sstv channel."));
        var reserved = app.Channels.GetAll().Select(ch => ch.Idx).ToHashSet();
        return (matches.SingleOrDefault(), slots.OrderBy(c => c.Index).FirstOrDefault(c => !c.IsConfigured && !reserved.Contains(c.Index)));
    }

    public async Task JoinAsync(MeshCoreSession session, CancellationToken ct)
    {
        var (existing, vacant) = await InspectAsync(session, ct).ConfigureAwait(false);
        if (existing == null)
        {
            if (vacant == null) throw new InvalidOperationException(L.T("No empty channel slot. Free a slot first."));
            var key = new FloodScope.ChannelName(SstvWire.Channel).ScopeKey();
            await session.AddChannelIfEmptyAsync(new(vacant.Index, SstvWire.Channel, key), ct).ConfigureAwait(false);
        }
        Check(session, ct);
        await app.Channels.SyncAsync(ct).ConfigureAwait(false);
        if (CurrentChannel() == null) throw new InvalidOperationException(L.T("Could not verify radio channels."));
        LoadChannel();
    }

    public async Task SendAsync(MeshCoreSession session, SstvPicture picture, string region, TimeSpan interval,
        IProgress<int> progress, CancellationToken ct, PictureRoute route = PictureRoute.Regional, IProgress<bool>? waiting = null)
    {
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
            if (slot == null || slot.Index != CurrentChannel()?.Index)
                throw new InvalidOperationException(L.T("Could not verify radio channels."));
            if (interval != Interval) throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
            int count = 0;
            foreach (var frame in picture.ReserveBatch())
            {
                await WaitForGapAsync(interval, ct).ConfigureAwait(false);
                await WaitForQuietAsync(interval, ct, waiting).ConfigureAwait(false);
                Check(session, ct);
                if (app.Messages.ScreenLocked) throw new OperationCanceledException();
                if (interval != Interval || CurrentChannel()?.Index != slot.Index)
                    throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
                await app.Channels.SendPictureFrameAsync(session, slot, scope, frame, ct, route == PictureRoute.Nearby).ConfigureAwait(false);
                Volatile.Write(ref _lastSubmission, Environment.TickCount64);
                progress.Report(++count);
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }
}
