using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Core.Services;

public sealed record ReceivedPicture(SstvUpdate Result, DateTimeOffset At, byte Path, double Snr);

/// <summary>Shares the ordinary XCAN inbox. No second reader, broadcaster or relay.</summary>
public sealed class SstvService(MeshApp app)
{
    private readonly object _lock = new();
    private MeshCoreSession? _source;
    private string? _owner;
    private SstvReceiver _receiver = new();
    private readonly List<ReceivedPicture> _recent = [];
    private SstvUpdate? _progress;
    private int _busy;

    public event Action? Changed;
    public (ReceivedPicture[] Recent, SstvUpdate? Progress) Snapshot()
    {
        lock (_lock)
        {
            if (_owner != app.RadioId) return ([], null);
            return ([.. _recent], app.Session == _source ? _progress : null);
        }
    }

    internal void EndSession()
    {
        lock (_lock) { _source = null; _receiver = new(); _progress = null; }
    }

    public void Clear()
    {
        lock (_lock) { _receiver = new(); _recent.Clear(); _progress = null; }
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
        lock (_lock)
        {
            if (_owner != owner) _recent.Clear();
            if (session != _source || owner != _owner)
            {
                _receiver = new();
                _source = session;
                _owner = owner;
            }
            var progress = _receiver.Push(packet.Data, now);
            if (progress == null) return;
            _progress = progress;
            if (progress.Image != null)
            {
                _recent.Insert(0, new(progress, now, packet.PathLength, packet.Snr));
                if (_recent.Count > 12) _recent.RemoveAt(12);
            }
        }
        Changed?.Invoke();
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
    }

    public async Task SendAsync(MeshCoreSession session, SstvPicture picture, string region, TimeSpan interval,
        IProgress<int> progress, CancellationToken ct)
    {
        var scope = new FloodScope.Region(SstvWire.Region(region));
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
                if (count != 0) await Task.Delay(interval, ct).ConfigureAwait(false);
                Check(session, ct);
                if (interval != Interval || CurrentChannel()?.Index != slot.Index)
                    throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
                await app.Channels.SendPictureFrameAsync(session, slot, scope, frame, ct).ConfigureAwait(false);
                progress.Report(++count);
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }
}
