using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Core.Services;

public sealed record SstvRepairStatus(string Id, DateTimeOffset Until, string Destination,
    int Remaining, bool Sending, int Sent, string? Error);

public readonly record struct SstvRadioSettings(double Frequency, double Bandwidth, byte SpreadingFactor, byte CodingRate, sbyte Power);

// One explicitly approved, public picture on one connection. No durable
// permission, no RF on startup, no automatic requests or public receipts.
public sealed partial class SstvService
{
    private sealed class Listener(MeshCoreSession session, byte slot, string owner, PictureRoute route, string region,
        TimeSpan interval, SstvRadioSettings settings, SstvRepairOffer offer)
    {
        internal readonly MeshCoreSession Session = session;
        internal readonly byte Slot = slot;
        internal readonly string Owner = owner;
        internal readonly PictureRoute Route = route;
        internal readonly string Region = region;
        internal readonly TimeSpan Interval = interval;
        internal readonly SstvRadioSettings Settings = settings;
        internal Timer? Expiry;
        internal readonly SstvRepairOffer Offer = offer;
        internal readonly CancellationTokenSource Stop = new();
        internal bool Sending;
        internal int Sent;
        internal string? Error;
    }

    public SstvRadioSettings? RadioSettings => app.SelfInfo is { } info
        ? new(info.RadioFrequency, info.RadioBandwidth, info.RadioSpreadingFactor, info.RadioCodingRate, info.TxPower) : null;
    private Listener? _listener;
    private void Expire(object? token)
    {
        lock (_lock)
        {
            if (token == null || _listener != token) return;
            ResetRepairsLocked();
        }
        Changed?.Invoke();
    }
    private void ResetRepairsLocked()
    {
        var last = _listener;
        _listener = null;
        if (last == null) return;
        last.Expiry?.Dispose();
        if (last.Sending) last.Stop.Cancel();
        else last.Stop.Dispose();
    }

    public void StopRepairs()
    {
        lock (_lock) ResetRepairsLocked();
        Changed?.Invoke();
    }

    private bool SameRadio(Listener x) => app.Session == x.Session && app.RadioId == x.Owner &&
        app.IsReady && x.Interval == Interval && x.Settings == RadioSettings && CurrentChannel()?.Index == x.Slot;

    public SstvRepairStatus? RepairStatus()
    {
        lock (_lock)
        {
            if (_listener is not { } x) return null;
            if (x.Offer.Until <= DateTimeOffset.UtcNow || !SameRadio(x))
            {
                ResetRepairsLocked();
                return null;
            }
            return new(x.Offer.Id, x.Offer.Until, x.Route == PictureRoute.Nearby ? L.T("Nearby") : x.Region,
                x.Offer.Remaining, x.Sending, x.Sent, x.Error);
        }
    }

    private void HandleRequest(MeshCoreSession session, byte channel, SstvRepairRequest request)
    {
        Listener x;
        lock (_lock)
        {
            if (_listener is not { } current || current.Session != session || channel != current.Slot ||
                current.Sending || current.Error != null || app.Messages.ScreenLocked ||
                Volatile.Read(ref _busy) != 0) return;
            x = current;
            if (!SameRadio(x) || DateTimeOffset.UtcNow >= x.Offer.Until)
            {
                ResetRepairsLocked();
                return;
            }
            if (!x.Offer.Matches(request, x.Route, x.Region, DateTimeOffset.UtcNow)) return;
            x.Sending = true;
        }
        _ = AnswerAsync(x, request);
    }

    private async Task AnswerAsync(Listener x, SstvRepairRequest request)
    {
        try
        {
            // Leave the radio's receive callback before verifying channel
            // assignments. Reserve any recovery indices only at send time.
            await Task.Yield();
            Changed?.Invoke();
            bool StillListening()
            {
                lock (_lock) return ReferenceEquals(_listener, x) && SameRadio(x);
            }
            int count = await SendBatchAsync(x.Session, x.Slot, () =>
            {
                lock (_lock)
                {
                    if (_listener != x || !SameRadio(x) || app.Messages.ScreenLocked) return [];
                    return x.Offer.Reserve(request, x.Route, x.Region, DateTimeOffset.UtcNow);
                }
            }, x.Region, x.Interval, null, x.Stop.Token, x.Route, null, x.Offer.Until, approved: x.Settings,
                authorize: StillListening).ConfigureAwait(false);
            lock (_lock) x.Sent += count;
        }
        catch (OperationCanceledException) when (x.Stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            // Any ambiguity stops this permission. Never reattempt a write
            // or fall back to a broader scope after a failed operation.
            lock (_lock) x.Error = e is ScopeRestoreException
                ? L.T("Scope not confirmed. Restart the companion before reconnecting.")
                : L.T("Auto-repair stopped. Check the connection and send again.");
        }
        finally
        {
            lock (_lock)
            {
                x.Sending = false;
                if (_listener != x) x.Stop.Dispose();
            }
            Changed?.Invoke();
        }
    }
}
