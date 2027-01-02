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
        Func<string, string, Task<bool>> confirm, IProgress<string> status, CancellationToken ct)
    {
        var scope = new FloodScope.Region(SstvWire.Region(region));
        if (send != null && !SstvWire.ValidImage(send.Bytes, send.Width, send.Height))
            throw new InvalidDataException();
        if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException(L.T("A picture is already sending."));
        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lifetime.CancelAfter(TimeSpan.FromMinutes(30));
            var (channel, free) = await InspectAsync(session, lifetime.Token).ConfigureAwait(false);
            if (channel == null || channel.Index != CurrentChannel()?.Index || free == null || free.Index == 0)
                throw new InvalidOperationException(L.T("Join #sstv and leave one extra slot empty."));
            var station = new S5Radio(this, app, session, scope, channel, free.Index);
            _private = station;
            try
            {
                var exchange = new S5Exchange(station, confirm, status);
                var result = await exchange.RunAsync(send, lifetime.Token).ConfigureAwait(false);
                if (result.Image is { } image && session == app.Session && app.RadioId == _owner)
                {
                    int n = (image.Bytes.Length + 127) / 128;
                    var entry = new SstvUpdate(Guid.NewGuid().ToString("N")[..16], result.Peer, n, n, result.Repairs, false, image);
                    lock (_lock)
                    {
                        if (session != app.Session || _owner != app.RadioId) return;
                        _recent.Insert(0, new(entry, DateTimeOffset.UtcNow, station.LastPath, station.Snr, true));
                        if (_recent.Count > HistoryLimit) _recent.RemoveAt(HistoryLimit);
                    }
                    Changed?.Invoke();
                }
            }
            finally
            {
                try { await station.ReleaseAsync().ConfigureAwait(false); }
                finally { _private = null; }
            }
        }
        finally { Volatile.Write(ref _busy, 0); }
    }

    private sealed class S5Radio(SstvService service, MeshApp owner, MeshCoreSession session, FloodScope.Region scope,
        ChannelInfo discovery, byte free) : IS5Station
    {
        private readonly Channel<S5Packet> _queue = Channel.CreateBounded<S5Packet>(64);
        private ChannelInfo? _slot;
        public byte LastPath { get; private set; }
        public double Snr { get; private set; }
        public TimeSpan Gap { get; } = service.Interval;

        public bool Owns(ChannelInfo info) => _slot is { } slot && slot.Index == info.Index &&
            slot.Name == info.Name && slot.Secret.SequenceEqual(info.Secret);

        public async Task InstallAsync(byte[] key, CancellationToken ct)
        {
            service.Check(session, ct);
            if (key.Length != 16 || key.All(b => b == 0) || key.SequenceEqual(discovery.Secret) ||
                key.SequenceEqual(Convert.FromBase64String("izOH6cXN6mrJ5e26oRXNcg==")) ||
                owner.Channels.GetAll().Any(c => c.Secret.SequenceEqual(key)))
                throw new InvalidOperationException(L.T("Choose a different session."));
            var target = new ChannelInfo(free, "SSTV temporary", key.ToArray());
            await session.AddChannelIfEmptyAsync(target, ct).ConfigureAwait(false);
            _slot = target;
        }

        public async Task ReleaseAsync()
        {
            _queue.Writer.TryComplete();
            if (_slot is not { } slot) return;
            try
            {
                if (!session.IsRunning) throw new IOException();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                await session.ClearTemporaryPictureSlotAsync(slot, stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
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
                if (_slot != null || !((payload.StartsWith("S5?", StringComparison.Ordinal) && payload.Length == 43) ||
                    (payload.StartsWith("S5!", StringComparison.Ordinal) && payload.Length == 50)) ||
                    (DateTimeOffset.UtcNow-m.SenderTimestamp).Duration() > TimeSpan.FromSeconds(90)) return false;
                _queue.Writer.TryWrite(new(payload, null, m.Text[..split], true));
            }
            else if (payload.Length is >= 26 and <= 100) _queue.Writer.TryWrite(new(payload, null));
            return true;
        }

        public void Input(MeshCoreSession sender, ChannelDatagram m)
        {
            if (sender != session || m.ChannelIndex != _slot?.Index || m.DataType != 0xffff || m.Data.Length is < 22 or > 149) return;
            LastPath = m.PathLength;
            Snr = m.Snr;
            _queue.Writer.TryWrite(new(null, m.Data));
        }

        public async Task<S5Packet> ReadAsync(CancellationToken ct) => await _queue.Reader.ReadAsync(ct).ConfigureAwait(false);

        public async Task SendAsync(S5Packet message, CancellationToken ct)
        {
            await service.WaitForGapAsync(Gap, ct).ConfigureAwait(false);
            await service.WaitForQuietAsync(Gap, ct).ConfigureAwait(false);
            service.Check(session, ct);
            if (service.Interval != Gap || service.CurrentChannel()?.Index != discovery.Index || owner.Messages.ScreenLocked)
                throw new OperationCanceledException();
            var address = message.Discovery ? discovery : _slot ?? throw new InvalidOperationException();
            await owner.Channels.SendPrivateFrameAsync(session, address, scope, message.Text, message.Data, ct).ConfigureAwait(false);
            Volatile.Write(ref service._lastSubmission, Environment.TickCount64);
        }
    }
}
