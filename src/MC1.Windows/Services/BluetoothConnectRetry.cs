using System.Threading.Channels;
using MeshCore;

namespace MC1.Windows.Services;

internal sealed class BluetoothUnavailableException(string message, bool pairedLinkDropped = false, Exception? inner = null) : TransportException(message, inner)
{
    public bool PairedLinkDropped { get; } = pairedLinkDropped;
}

internal static class BluetoothFailure
{
    // Stale ATT handles or a changed server database can be rediscovered before sending any commands.
    internal static bool StaleAttribute(byte? error) => error is 0x01 or 0x0A or 0x12;
    internal static bool RequiresAuthentication(byte? error) => error is 0x05 or 0x08 or 0x0C or 0x0F;

    // Windows also reports ATT failures as E_BLUETOOTH_ATT_* HRESULTs
    // instead of returning GattCommunicationStatus.ProtocolError.
    internal static byte? AttError(Exception error) =>
        ((uint)error.HResult & 0xFFFFFF00) == 0x80650000 ? (byte)error.HResult : null;

    // Windows can supply a blank message, or include device identifiers in the message.
    internal static string Diagnostic(Exception error) => $"{error.GetType().Name}, HRESULT 0x{error.HResult:X8}";

    internal static bool NeedsMessage(Exception error) =>
        error is not OperationCanceledException && string.IsNullOrWhiteSpace(error.Message);

    // A closed handle can be reported by a write before ConnectionStatusChanged
    // arrives. A timeout alone does not establish that a working link was lost.
    internal static bool HandleLost(Exception error) =>
        error is ObjectDisposedException ||
        error.HResult is unchecked((int)0x80000013)  // RO_E_CLOSED
            or unchecked((int)0x8007048F);          // ERROR_DEVICE_NOT_CONNECTED

    // A stale, saved Windows link can abort CCCD setup with an empty E_ABORT.
    // Only this setup operation can retry it. No pairing or radio writes are replayed.
    internal static bool RetrySubscription(Exception error, bool paired, CancellationToken ct) =>
        paired && !ct.IsCancellationRequested && error is System.Runtime.InteropServices.COMException
        && error.HResult == unchecked((int)0x80004004);

    internal static string Fallback => L.T("Windows couldn’t connect over Bluetooth. Check the radio is nearby and free, then try again.");

    internal static TransportException Explain(Exception error)
    {
        TransportException result = error is BluetoothUnavailableException unavailable
            ? new BluetoothUnavailableException(Fallback, unavailable.PairedLinkDropped, error)
            : new TransportException(Fallback, error);
        if (error.Data.Contains(BluetoothErrors.PairingKey)) result.Data[BluetoothErrors.PairingKey] = true;
        return result;
    }
}

internal enum BluetoothStatusCheck { Ignored, Confirmed, Lost, TimedOut }

internal enum BluetoothFrameWrite { Acknowledged, Unacknowledged, Unsupported }

internal static class BluetoothFrame
{
    // Ask the radio to acknowledge the first command when possible. A write
    // command alone cannot signal a protected UART refusing an unencrypted link.
    internal static BluetoothFrameWrite Mode(bool canAcknowledge, bool canSendCommand, bool first, int bytes, int pdu)
    {
        if (canSendCommand && (!first || !canAcknowledge) && bytes <= pdu - 3)
            return BluetoothFrameWrite.Unacknowledged;
        return canAcknowledge ? BluetoothFrameWrite.Acknowledged : BluetoothFrameWrite.Unsupported;
    }
}

/// <summary>Some Windows Bluetooth operations keep running after cancellation. Bound the
/// caller's wait and dispose late handles without letting them replace a newer connection.</summary>
internal static class BluetoothSetup
{
    internal static async Task<T> WaitAsync<T>(Func<CancellationToken, Task<T>> start, CancellationToken ct, Action<T>? release = null,
        TimeSpan? timeout = null)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(15));
        var pending = start(deadline.Token);
        try
        {
            return await pending.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            _ = FinishAsync();
            ct.ThrowIfCancellationRequested();
            throw new TransportException(L.T("Windows took too long to set up Bluetooth. Close other radio apps and try again."), ex);
        }

        async Task FinishAsync()
        {
            try
            {
                var result = await pending.ConfigureAwait(false);
                release?.Invoke(result);
            }
            catch { /* No caller remains to own the result. */ }
        }
    }
}

/// <summary>One notification stream per GATT attempt. A dropped subscription cannot be reactivated
/// by Windows reconnecting the underlying device before discovery finishes.</summary>
internal sealed class BluetoothNotificationLink
{
    private const int Discovering = 0, Subscribing = 1, Active = 2, Closed = 3;
    private int _state;
    private TaskCompletionSource? _checking;
    internal Channel<byte[]> Frames { get; } = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    internal bool IsActive => Volatile.Read(ref _state) == Active;

    internal void BeginSubscription() => Interlocked.CompareExchange(ref _state, Subscribing, Discovering);
    internal bool TryActivate(bool deviceConnected, bool sessionClosed)
    {
        // Device status can lag behind the UART's session, including while
        // the status callback is being registered. Never revive that stream.
        if (!deviceConnected || sessionClosed)
        {
            Close();
            return false;
        }
        return Interlocked.CompareExchange(ref _state, Active, Subscribing) == Subscribing;
    }

    // Discovery can start while offline. Once subscription begins, a disconnect
    // invalidates this attempt even if the next status immediately says connected.
    internal bool Drop() => Volatile.Read(ref _state) != Discovering && Close();

    // Device status and the service session are reported independently. Only the
    // original, live subscription may survive. Never initiate a read while offline.
    internal Task<BluetoothStatusCheck> CheckDisconnectAsync(Func<bool> sameActiveSession,
        Func<bool> connected, Func<CancellationToken, Task<bool>> subscribed,
        Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        VerifyAsync(async ct =>
        {
            delay ??= Task.Delay;
            for (var i = 0; i < 6; i++)
            {
                if (!IsActive || !sameActiveSession()) return false;
                await delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
                if (!IsActive || !sameActiveSession()) return false;
                if (connected())
                    return await subscribed(ct).ConfigureAwait(false) && IsActive && sameActiveSession() && connected();
            }
            return false;
        });

    // An ambiguous device-level disconnect gets one bounded check on this subscription.
    // A real loss or local shutdown wins over a late positive result. Never replay a write.
    internal async Task<BluetoothStatusCheck> VerifyAsync(Func<CancellationToken, Task<bool>> probe,
        TimeSpan? timeout = null)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!IsActive || Interlocked.CompareExchange(ref _checking, gate, null) is not null)
            return BluetoothStatusCheck.Ignored;
        try
        {
            if (!IsActive) return BluetoothStatusCheck.Ignored;
            using var deadline = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(1));
            try
            {
                if (await probe(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false))
                    return IsActive ? BluetoothStatusCheck.Confirmed : BluetoothStatusCheck.Ignored;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                return Drop() ? BluetoothStatusCheck.TimedOut : BluetoothStatusCheck.Ignored;
            }
            catch (Exception) { /* An unreadable subscription is unsafe to reuse. */ }
            return Drop() ? BluetoothStatusCheck.Lost : BluetoothStatusCheck.Ignored;
        }
        finally
        {
            Interlocked.CompareExchange(ref _checking, null, gate);
            gate.TrySetResult();
        }
    }

    internal async ValueTask<bool> CanWriteAsync(CancellationToken ct)
    {
        while (IsActive && Volatile.Read(ref _checking) is { } gate)
            await gate.Task.WaitAsync(ct).ConfigureAwait(false);
        return IsActive;
    }

    internal bool Close()
    {
        var previous = Interlocked.Exchange(ref _state, Closed);
        Volatile.Read(ref _checking)?.TrySetResult();
        if (previous != Closed) Frames.Writer.TryComplete();
        return previous == Active;
    }
}

internal enum BluetoothLinkWait { Full, First, AfterUnreachable }

/// <summary>Wait for a steady Windows link before trusting saved service handles.</summary>
internal static class BluetoothLinkCheck
{
    internal static async Task<(bool Stable, int Drops, bool Idle)> WaitAsync(
        Func<(bool Device, bool Session)> sample, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<int>? observedDrops = null,
        BluetoothLinkWait mode = BluetoothLinkWait.Full)
    {
        // Maintenance is asynchronous. If neither side has moved, use a live service
        // lookup to initiate the connection instead of spending six seconds idle.
        // Once either side responds, allow time for authentication to settle.
        var (idleLimit, maxSamples) = mode switch
        {
            BluetoothLinkWait.First => (20, 60),
            BluetoothLinkWait.AfterUnreachable => (5, 20),
            BluetoothLinkWait.Full => (0, 60),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        delay ??= Task.Delay;
        ct.ThrowIfCancellationRequested();
        var lastDrop = observedDrops?.Invoke() ?? 0;
        var sawActivity = lastDrop != 0;
        var active = 0;
        var drops = 0;
        for (var i = 1; i <= maxSamples; i++)
        {
            await delay(TimeSpan.FromMilliseconds(100), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var (device, session) = sample();
            var currentDrop = observedDrops?.Invoke() ?? 0;
            sawActivity |= device || session || currentDrop != lastDrop;
            if (!sawActivity && i == idleLimit) return (false, drops, true);

            // A disconnect and reconnect can both take place between polls.
            // Count an interrupted window once even when both sources saw it.
            if (!device || !session || currentDrop != lastDrop)
            {
                if (active > 0) drops++;
                active = 0;
                lastDrop = currentDrop;
            }
            if (device && session && ++active == 10) return (true, drops, false);
        }
        return (false, drops, false);
    }
}

internal enum BluetoothDiscovery { CachedFirst, UncachedFirst, UncachedOnly }

/// <summary>Retry discovery and subscription only, before the session sends any commands.</summary>
internal static class BluetoothConnectRetry
{
    // A matching advertisement confirms a nearby radio, not a live GATT
    // session. On a disconnected link a cached service can succeed immediately
    // and then fail on the write characteristic. Use the same direct live
    // discovery that recovers this case, without a competing session request.
    internal static async Task<(BluetoothDiscovery Discovery, bool SessionFirst)> PlanAsync(
        int attempt, bool paired, Func<bool> disconnected, Func<CancellationToken, Task<bool>> advertising,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (attempt == 1 && paired && disconnected())
        {
            var seen = await advertising(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (seen && disconnected())
                return (BluetoothDiscovery.UncachedOnly, false);
        }
        return (paired, attempt) switch
        {
            (false, _) => (BluetoothDiscovery.UncachedFirst, true),
            (true, 1) => (BluetoothDiscovery.CachedFirst, true),
            (true, 2) => (BluetoothDiscovery.UncachedOnly, false),
            (true, 3) => (BluetoothDiscovery.UncachedOnly, true),
            _ => throw new ArgumentOutOfRangeException(nameof(attempt))
        };
    }

    internal static BluetoothDiscovery ForLink(BluetoothDiscovery planned, bool stable) =>
        planned == BluetoothDiscovery.CachedFirst && !stable ? BluetoothDiscovery.UncachedOnly : planned;

    private static bool IsTransient(Exception error) =>
        error is BluetoothUnavailableException || BluetoothFailure.HandleLost(error) ||
        BluetoothFailure.StaleAttribute(BluetoothFailure.AttError(error)) ||
        error.HResult == unchecked((int)0x800705B4); // ERROR_TIMEOUT

    internal static async Task RunAsync(Func<int, CancellationToken, Task> open, Func<Task> cleanup,
        Action<int, Exception> retrying, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        BluetoothUnavailableException? dropped = null;
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await open(attempt, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return;
            }
            catch (Exception error)
            {
                // Never keep a service or characteristic from a previous device handle.
                await cleanup().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                // Classify the original Windows error before supplying any missing message.
                var transient = IsTransient(error);
                if (error is BluetoothUnavailableException { PairedLinkDropped: true } loss) dropped = loss;
                if (!transient || attempt >= 3)
                {
                    if (transient && dropped != null && dropped != error)
                        throw new BluetoothUnavailableException(BluetoothFailure.NeedsMessage(dropped) ? BluetoothFailure.Fallback : dropped.Message,
                            pairedLinkDropped: true, inner: error);
                    if (BluetoothFailure.StaleAttribute(BluetoothFailure.AttError(error)))
                        throw new TransportException(L.T("The Bluetooth service changed. Check the companion BLE firmware and reconnect."), error);
                    if (BluetoothFailure.RequiresAuthentication(BluetoothFailure.AttError(error)))
                    {
                        var denied = new BluetoothPairingException(L.T("The radio refused Bluetooth authentication. Check its saved connection in Windows Bluetooth settings."), error);
                        denied.Data[BluetoothErrors.PairingKey] = true;
                        throw denied;
                    }
                    if (BluetoothFailure.NeedsMessage(error)) throw BluetoothFailure.Explain(error);
                    throw;
                }
                retrying(attempt + 1, error);
                await delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
            }
        }
    }
}
