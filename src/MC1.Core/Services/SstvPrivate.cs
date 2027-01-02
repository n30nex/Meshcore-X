using System.Security.Cryptography;
using System.Threading.Channels;
using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Core.Services;

public sealed partial class SstvService
{
    private S5Radio? _private;
    public static bool SupportsPrivate => S5Link.Supported;

    internal bool IsTemporary(ChannelInfo info) => _private?.Owns(info) == true;

    // Only an explicitly opened exchange can see control traffic. Ordinary chat
    // and background public-picture reception never open a slot or send a reply.
    internal bool PrivateText(MeshCoreSession sender, ChannelMessage msg) => _private?.Input(sender, msg) == true;
    internal void PrivateData(MeshCoreSession sender, ChannelDatagram msg) => _private?.Input(sender, msg);

    public async Task ExchangePrivateAsync(MeshCoreSession session, SstvImage? send, string region,
        Func<string, string, Task<bool>> confirm, IProgress<string> status, CancellationToken ct,
        PrivatePacketMode mode = PrivatePacketMode.Binary, IProgress<double>? progress = null, IProgress<TimeSpan>? waiting = null,
        Action<int, int>? packetProgress = null)
    {
        var scope = new FloodScope.Region(SstvWire.Region(region));
        if (send != null && !SstvWire.ValidImage(send.Bytes, send.Width, send.Height))
            throw new InvalidDataException();
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException(L.T("A picture is already sending."));
        try
        {
            // Time out unanswered phases, not long transfers that are making progress.
            var (channel, free) = await InspectAsync(session, ct, mode).ConfigureAwait(false);
            if (channel == null || channel.Index != CurrentChannel()?.Index || free == null || free.Index == 0)
                throw new InvalidOperationException(L.T("Join #sstv and leave one extra slot empty."));
            var station = new S5Radio(this, app, session, scope, channel, free.Index, mode);
            _private = station;
            bool scopeUncertain = false;
            try
            {
                void Received(SstvImage image, string peer, int repairs)
                {
                    int n = (image.Bytes.Length + mode.ChunkSize() - 1) / mode.ChunkSize();
                    var entry = new SstvUpdate(Guid.NewGuid().ToString("N")[..16], peer, n, n, repairs, false, image);
                    lock (_lock)
                    {
                        if (session != app.Session || app.RadioId == null || _owner != app.RadioId || app.Messages.ScreenLocked)
                            throw new OperationCanceledException();
                        _recent.Insert(0, new(entry, DateTimeOffset.UtcNow, station.LastPath, station.Snr, true));
                        if (_recent.Count > HistoryLimit) _recent.RemoveAt(HistoryLimit);
                    }
                    Changed?.Invoke();
                }
                var exchange = new S5Exchange(station, confirm, status, mode, progress, Received, waiting, packetProgress);
                await exchange.RunAsync(send, ct).ConfigureAwait(false);
            }
            catch (ScopeRestoreException) { scopeUncertain = true; throw; }
            finally
            {
                try { await station.ReleaseAsync().ConfigureAwait(false); }
                catch (InvalidOperationException) when (scopeUncertain)
                {
                    throw new InvalidOperationException(L.T("Scope and cleanup unconfirmed. Restart the radio and check the SSTV temporary slot."));
                }
                finally { _private = null; }
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private sealed class S5Radio(SstvService service, MeshApp owner, MeshCoreSession session, FloodScope.Region scope,
        ChannelInfo discovery, byte free, PrivatePacketMode mode) : IS5Station
    {
        private readonly Channel<S5Packet> _queue = Channel.CreateBounded<S5Packet>(64);
        private readonly string? _radioId = owner.RadioId;
        private BorrowedSlot? _lease;
        private ChannelInfo? _slot;
        public byte LastPath { get; private set; }
        public double Snr { get; private set; }
        private readonly SstvRadioSettings? _approvedSettings = service.RadioSettings;
        public TimeSpan Gap { get; } = service.Interval;

        public bool Owns(ChannelInfo info) => _slot is { } slot && slot.Index == info.Index &&
            slot.Name == info.Name && slot.Secret.SequenceEqual(info.Secret);

        public async Task InstallAsync(byte[] key, CancellationToken ct)
        {
            service.Check(session, ct, mode);
            if (key.Length != 16 || key.All(b => b == 0) || key.SequenceEqual(discovery.Secret) ||
                key.SequenceEqual(Convert.FromBase64String("izOH6cXN6mrJ5e26oRXNcg==")) ||
                owner.Channels.GetAll().Any(c => c.Secret.SequenceEqual(key)))
                throw new InvalidOperationException(L.T("Choose a different session."));
            var target = new ChannelInfo(free, TemporarySlotName, key.ToArray());
            try
            {
                await session.AddChannelIfEmptyAsync(target, ct, beforeWrite: () =>
                {
                    _lease = service.Borrow(session, _radioId, target);
                    _slot = target;
                }).ConfigureAwait(false);
            }
            finally
            {
                if (_slot == null) CryptographicOperations.ZeroMemory(target.Secret);
            }
        }

        public async Task ReleaseAsync()
        {
            _queue.Writer.TryComplete();
            if (_slot is not { } slot || _lease is not { } lease) return;
            try
            {
                if (!service.SameCompanion(session, _radioId)) throw new IOException();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                await session.ClearTemporaryPictureSlotAsync(slot, stop.Token).ConfigureAwait(false);
                service.EndBorrow(lease, confirmed: true);
            }
            catch (Exception)
            {
                // A refusal on a live session is not a lost link. It must
                // never authorize an erase at some later, unrelated drop.
                if (session.IsRunning && session.Transport.IsConnected)
                    service.EndBorrow(lease, confirmed: false);
                throw new InvalidOperationException(L.T("Check the SSTV temporary slot on your radio. Cleanup was not confirmed."));
            }
            finally { CryptographicOperations.ZeroMemory(slot.Secret); }
        }

        public bool Input(MeshCoreSession sender, ChannelMessage m)
        {
            if (sender != session || m.TextType != 0 || (m.ChannelIndex != discovery.Index && m.ChannelIndex != _slot?.Index)) return false;
            int split = m.Text.LastIndexOf(": ", StringComparison.Ordinal);
            if (split < 0) return false;
            string payload = m.Text[(split+2)..].TrimEnd('\0');
            if (m.ChannelIndex == discovery.Index)
            {
                string prefix = mode == PrivatePacketMode.Short ? "S4" : "S5";
                if (!((payload.StartsWith(prefix + "?", StringComparison.Ordinal) && payload.Length == 43) ||
                    (payload.StartsWith(prefix + "!", StringComparison.Ordinal) && payload.Length == 50)) ||
                    (DateTimeOffset.UtcNow-m.SenderTimestamp).Duration() > TimeSpan.FromSeconds(90)) return false;
                _queue.Writer.TryWrite(new(payload, null, m.Text[..split], true));
            }
            else if (payload.Length >= 26 && payload.Length <= (mode == PrivatePacketMode.Short ? 80 : 100))
                _queue.Writer.TryWrite(new(payload, null, Path: m.PathLength, Snr: m.Snr ?? 0));
            return true;
        }

        public void Input(MeshCoreSession sender, ChannelDatagram m)
        {
            if (mode != PrivatePacketMode.Binary || sender != session || m.ChannelIndex != _slot?.Index ||
                m.DataType != 0xffff || m.Data.Length is < 22 or > 149) return;
            _queue.Writer.TryWrite(new(null, m.Data, Path: m.PathLength, Snr: m.Snr));
        }

        public void Accepted(S5Packet message)
        {
            LastPath = message.Path;
            Snr = message.Snr;
        }

        public async Task<S5Packet> ReadAsync(CancellationToken ct) => await _queue.Reader.ReadAsync(ct).ConfigureAwait(false);

        public async Task SendAsync(S5Packet message, CancellationToken ct)
        {
            await service.WaitForGapAsync(Gap, ct).ConfigureAwait(false);
            await service.WaitForQuietAsync(Gap, ct).ConfigureAwait(false);
            service.Check(session, ct, mode);
            if (owner.Messages.ScreenLocked) throw new OperationCanceledException();
            bool StillApproved() => service._private == this && service.Interval == Gap &&
                _approvedSettings != null && service.RadioSettings == _approvedSettings &&
                service.CurrentChannel()?.Index == discovery.Index;
            if (!StillApproved())
                throw new InvalidOperationException(L.T("Radio settings changed. Review the picture again."));
            var address = message.Discovery ? discovery : _slot ?? throw new InvalidOperationException();
            await owner.Channels.SendPrivateFrameAsync(session, address, scope, message.Text, message.Data,
                ct, mode == PrivatePacketMode.Short, StillApproved).ConfigureAwait(false);
            Volatile.Write(ref service._lastSubmission, Environment.TickCount64);
        }
    }
}
