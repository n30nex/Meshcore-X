using System.Runtime.InteropServices;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MeshCore;

internal static class BluetoothChecks
{
    public static void Run(Action<bool, string> check)
    {
        CheckDiscoveryAsync(check).GetAwaiter().GetResult();
        CheckSetupAsync(check).GetAwaiter().GetResult();
        CheckLinkTiming(check);

        var connected = Simulate([]);
        check(connected.Error is null && connected.Trace == "open" && connected.Delays.Count == 0,
            "A successful first connection incurs no retry delay or cleanup");

        var recovered = Simulate([new BluetoothUnavailableException("Unreachable"), new ObjectDisposedException("GATT")]);
        check(recovered.Error is null && recovered.Trace == "open cleanup retry delay open cleanup retry delay open" &&
            recovered.Delays.Count == 2 && recovered.Delays[0] > TimeSpan.Zero && recovered.Delays[1] > recovered.Delays[0],
            "Bluetooth discards unreachable and stale handles before each retry and retains the working link");
        var stale = Simulate([new COMException("", unchecked((int)0x80650001))]);
        check(stale.Error == null && stale.Trace == "open cleanup retry delay open",
            "Windows invalid ATT handle HRESULTs force fresh discovery before any command is sent");
        var denied = Simulate([new COMException("", unchecked((int)0x80650005))]);
        check(denied.Error?.Data.Contains(BluetoothErrors.PairingKey) == true && denied.Trace == "open cleanup",
            "An ATT authentication HRESULT requests PIN help without repeating a rejected handshake");

        CheckFailures(check);
        CheckSubscriptionLifetime(check);
        CheckActiveStatusAsync(check).GetAwaiter().GetResult();
        CheckWriteLifetimeAsync(check).GetAwaiter().GetResult();
        CheckBlankErrors(check);
        CheckRepair(check);
    }

    private static async Task CheckSetupAsync(Action<bool, string> check)
    {
        var radio = new ConnectionTarget(ConnectionKind.Bluetooth, "CC3344556677", "Test radio");
        var other = radio with { };
        check(BluetoothRepair.FixedPinFor(radio) == null, "A display radio uses the Windows PIN prompt by default");
        await BluetoothRepair.WithFixedPinAsync(radio, "012345", () =>
        {
            check(BluetoothRepair.FixedPinFor(radio) == "012345" && BluetoothRepair.FixedPinFor(other) == null,
                "An explicit fixed PIN applies to this attempt only, even across equal connection records");
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        check(BluetoothRepair.FixedPinFor(radio) == null, "A later reconnect never inherits a fixed PIN");
        try { await BluetoothRepair.WithFixedPinAsync(radio, "112233", () => throw new TransportException("test")).ConfigureAwait(false); }
        catch (TransportException) { }
        check(BluetoothRepair.FixedPinFor(radio) == null, "A failed attempt releases the fixed PIN");
        var ran = false;
        try { await BluetoothRepair.WithFixedPinAsync(radio, "12x456", () => { ran = true; return Task.CompletedTask; }).ConfigureAwait(false); }
        catch (InvalidOperationException) { }
        check(!ran, "Invalid PIN input never prompts the radio");
        check(BluetoothFrame.Mode(true, true, true, 8, 23) == BluetoothFrameWrite.Acknowledged &&
            BluetoothFrame.Mode(true, true, false, 20, 23) == BluetoothFrameWrite.Unacknowledged &&
            BluetoothFrame.Mode(true, true, false, 21, 23) == BluetoothFrameWrite.Acknowledged &&
            BluetoothFrame.Mode(false, true, true, 21, 23) == BluetoothFrameWrite.Unsupported &&
            BluetoothFrame.Mode(false, true, true, 244, 247) == BluetoothFrameWrite.Unacknowledged,
            "An authenticated first command is acknowledged when possible and raw writes never exceed the negotiated payload");
        check(BluetoothFailure.StaleAttribute(1) && BluetoothFailure.StaleAttribute(0x0a) && BluetoothFailure.StaleAttribute(0x12)
            && !BluetoothFailure.StaleAttribute(null) && !BluetoothFailure.StaleAttribute(5)
            && new byte[] { 5, 8, 12, 15 }.All(code => BluetoothFailure.RequiresAuthentication(code)),
            "Invalid handles require rediscovery, while authentication failures need the user");

        var lookup = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var released = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var connecting = BluetoothSetup.WaitAsync(_ => lookup.Task, cancel.Token, value => released.TrySetResult(value));
        cancel.Cancel();
        try { await connecting.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        check(connecting.IsCanceled && !released.Task.IsCompleted, "Cancel returns before a blocked driver finishes lookup");
        lookup.SetResult(42);
        check(await released.Task.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false) == 42,
            "A late driver result is released instead of reopening a canceled GATT session");

        var subscription = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timed = BluetoothSetup.WaitAsync(_ => subscription.Task, default, timeout: TimeSpan.FromMilliseconds(1));
        try { await timed.ConfigureAwait(false); }
        catch (TransportException) { }
        subscription.SetResult(true);
        check(timed.IsFaulted && timed.Exception?.InnerException is TransportException { InnerException: OperationCanceledException },
            "A missing subscription callback has a deadline and cannot revive the session");

        var tcp = new ConnectionTarget(ConnectionKind.Tcp, "127.0.0.1", Port: 5000);
        var refusal = new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused);
        var message = ConnectViewModel.Friendly(tcp, new TransportException("test", refusal));
        check(message.Contains("127.0.0.1:5000", StringComparison.Ordinal) && message != "test",
            "A TCP refusal points to the configured endpoint");
    }

    private static async Task CheckDiscoveryAsync(Action<bool, string> check)
    {
        var scans = 0;
        var seen = false;
        var offline = true;
        Task<bool> Scan(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            scans++;
            return Task.FromResult(seen);
        }
        Task<(BluetoothDiscovery Discovery, bool SessionFirst)> Plan(int attempt, bool paired = true) =>
            BluetoothConnectRetry.PlanAsync(attempt, paired, () => offline, Scan, default);

        var pairedPlans = await Task.WhenAll(Enumerable.Range(1, 3).Select(a => Plan(a))).ConfigureAwait(false);
        check(pairedPlans[0] == (BluetoothDiscovery.CachedFirst, true),
            "A quiet saved radio starts by establishing a steady session before using the saved UART");
        check(pairedPlans[1] == (BluetoothDiscovery.UncachedOnly, false) &&
            pairedPlans[2] == (BluetoothDiscovery.UncachedOnly, true),
            "Paired retries use independent live discovery and then a maintained session with fresh discovery");
        check(BluetoothConnectRetry.ForLink(pairedPlans[0].Discovery, stable: true) == BluetoothDiscovery.CachedFirst &&
            BluetoothConnectRetry.ForLink(pairedPlans[0].Discovery, stable: false) == BluetoothDiscovery.UncachedOnly &&
            BluetoothConnectRetry.ForLink(pairedPlans[2].Discovery, stable: true) == BluetoothDiscovery.UncachedOnly &&
            BluetoothConnectRetry.ForLink(BluetoothDiscovery.UncachedFirst, stable: false) == BluetoothDiscovery.UncachedFirst,
            "Only a steady session can use cached characteristics on the session-first path");
        var unpaired = await Task.WhenAll(Enumerable.Range(1, 3).Select(a => Plan(a, false))).ConfigureAwait(false);
        check(unpaired.All(p => p == (BluetoothDiscovery.UncachedFirst, true)) && scans == 1,
            "Unpaired radios and retries skip the saved radio scan");

        seen = true;
        var cold = await Plan(1).ConfigureAwait(false);
        check(cold == (BluetoothDiscovery.UncachedOnly, false) && scans == 2,
            "An advertising paired radio starts with direct live UART and characteristic discovery");
        check(BluetoothConnectRetry.ForLink(cold.Discovery, false) == BluetoothDiscovery.UncachedOnly &&
              BluetoothConnectRetry.ForLink(cold.Discovery, true) == BluetoothDiscovery.UncachedOnly,
            "A recently seen radio cannot fall back to a cached service on the first lookup");
        offline = false;
        check(await Plan(1).ConfigureAwait(false) == pairedPlans[0] && scans == 2,
            "An existing connection skips scanning and still requires a steady session");
        offline = true;
        var reconnect = await Plan(1).ConfigureAwait(false);
        check(reconnect == (BluetoothDiscovery.UncachedOnly, false) && scans == 3,
            "Reconnect to an advertising radio without waiting on an idle maintenance session");
        var second = await BluetoothConnectRetry.PlanAsync(2, true, () => offline, Scan, default);
        var third = await BluetoothConnectRetry.PlanAsync(3, true, () => offline, Scan, default);
        check(second == (BluetoothDiscovery.UncachedOnly, false) &&
            third == (BluetoothDiscovery.UncachedOnly, true) && scans == 3,
            "A failed live lookup retains fresh-handle and maintained recovery attempts");
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var plan = BluetoothConnectRetry.PlanAsync(1, true, () => offline, _ => pending.Task, default);
        offline = false;
        pending.SetResult(true);
        check(await plan.ConfigureAwait(false) == pairedPlans[0],
            "A link established during the scan takes precedence over its last advertisement");

        using var stop = new CancellationTokenSource();
        var canceled = BluetoothConnectRetry.PlanAsync(1, true, () => true,
            _ => { stop.Cancel(); return Task.FromResult(true); }, stop.Token);
        try { await canceled.ConfigureAwait(false); }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { }
        check(canceled.IsCanceled, "Cancellation wins even if the saved radio appears at the same instant");
    }

    private static void CheckFailures(Action<bool, string> check)
    {
        var last = new BluetoothUnavailableException("Still unreachable");
        var exhausted = Simulate([new BluetoothUnavailableException("Offline"), new BluetoothUnavailableException("Offline"), last]);
        check(exhausted.Error == last && exhausted.Trace == "open cleanup retry delay open cleanup retry delay open cleanup",
            "Bluetooth stops after three failed attempts and releases the last handle");
        check(exhausted.Error is BluetoothUnavailableException { PairedLinkDropped: false },
            "Bluetooth never infers a paired link drop from repeated offline attempts");

        var dropped = new BluetoothUnavailableException("Link dropped", pairedLinkDropped: true);
        var mixed = Simulate([new BluetoothUnavailableException("Offline"), dropped, new BluetoothUnavailableException("Unreachable")]);
        check(mixed.Error is BluetoothUnavailableException { PairedLinkDropped: true } && mixed.Trace == exhausted.Trace,
            "Bluetooth preserves evidence of a paired link drop when the final attempt is unreachable");

        var denied = new TransportException("Pairing rejected");
        var permanent = Simulate([denied]);
        check(permanent.Error == denied && permanent.Trace == "open cleanup",
            "Bluetooth reports permanent pairing failures without retrying");
        var rejected = Simulate([dropped, new BluetoothUnavailableException("Unreachable"), denied]);
        check(rejected.Error == denied && rejected.Trace == exhausted.Trace,
            "An earlier link drop never overrides a permanent Bluetooth failure");

        var cancelled = Simulate([new OperationCanceledException()]);
        check(cancelled.Error is OperationCanceledException && cancelled.Trace == "open cleanup",
            "Cancelling Bluetooth discovery releases the pending connection");
        var interrupted = Simulate([new BluetoothUnavailableException("Offline")], cancelDelay: true);
        check(interrupted.Error is OperationCanceledException && interrupted.Trace == "open cleanup retry delay",
            "Cancelling Bluetooth backoff prevents another connection attempt");
    }

    private static void CheckLinkTiming(Action<bool, string> check)
    {
        static (bool Stable, int Drops, bool Idle, int Ticks) Probe(BluetoothLinkWait mode,
            Func<int, (bool Device, bool Session)> sample, Func<int, int>? drops = null)
        {
            var tick = 0;
            var result = BluetoothLinkCheck.WaitAsync(() => sample(++tick), default, (_, _) => Task.CompletedTask,
                drops is null ? null : () => drops(tick), mode).GetAwaiter().GetResult();
            return (result.Stable, result.Drops, result.Idle, tick);
        }

        static (bool, bool) Silent(int _) => (false, false);
        static (bool, bool) BriefDrop(int tick) => (tick != 6, tick != 6);
        static int DroppedAtSix(int tick) => tick >= 6 ? 1 : 0;
        check(Probe(BluetoothLinkWait.Full, BriefDrop) == (true, 1, false, 16),
            "Bluetooth waits for a continuous link after a short drop");
        check(Probe(BluetoothLinkWait.Full, _ => (true, true), DroppedAtSix) == (true, 1, false, 15),
            "A brief disconnect between samples restarts the stability check");
        check(Probe(BluetoothLinkWait.Full, BriefDrop, DroppedAtSix) == (true, 1, false, 16),
            "Polling and a disconnect event count a single interruption once");
        check(Probe(BluetoothLinkWait.Full, t => (true, t % 2 == 1)) == (false, 30, false, 60),
            "Bluetooth recognises repeated link drops within the setup limit");
        check(Probe(BluetoothLinkWait.Full, Silent) == (false, 0, false, 60),
            "The final attempt gives an offline radio the full wait without inferring a drop");

        check(Probe(BluetoothLinkWait.First, Silent) == (false, 0, true, 20),
            "A silent first attempt switches to live discovery after twenty samples");
        // The advertised radio briefly came online, then dropped at about 1.1 s.
        // Wait through that interruption on this attempt, including the lagging
        // GATT session, before requesting either UART characteristic.
        check(Probe(BluetoothLinkWait.First, t => (t is >= 4 and < 11 or >= 14, t is >= 5 and < 11 or >= 17),
            t => t >= 11 ? 1 : 0) == (true, 1, false, 26),
            "A paired radio settling after a drop gets a fresh stable window on its first session");
        check(Probe(BluetoothLinkWait.First, t => (t >= 20, t >= 20)) == (true, 0, false, 29),
            "A link arriving on the idle boundary still gets ten steady samples");
        check(Probe(BluetoothLinkWait.First, t => (t == 2, false)) == (false, 0, false, 60) &&
            Probe(BluetoothLinkWait.First, t => (false, t == 2)) == (false, 0, false, 60),
            "Even brief activity on either side prevents the idle cutoff");
        check(Probe(BluetoothLinkWait.First, Silent, _ => 1) == (false, 0, false, 60) &&
            Probe(BluetoothLinkWait.First, Silent, DroppedAtSix) == (false, 0, false, 60),
            "A disconnect before or between polls counts as activity even without an online sample");

        check(Probe(BluetoothLinkWait.AfterUnreachable, Silent) == (false, 0, true, 5),
            "An unreachable radio with no activity exits after five samples");
        check(Probe(BluetoothLinkWait.AfterUnreachable, t => (t >= 5, t >= 11)) == (true, 0, false, 20),
            "A device waking on the fifth sample can finish connecting on the last sample");
        check(Probe(BluetoothLinkWait.AfterUnreachable, Silent, t => t >= 2 ? 1 : 0) == (false, 0, false, 20),
            "A callback during recovery prevents an idle cutoff without extending the retry limit");

        using var stop = new CancellationTokenSource();
        var reads = 0;
        var stopped = false;
        try
        {
            BluetoothLinkCheck.WaitAsync(() => (++reads > 0, true), stop.Token,
                (_, _) => { stop.Cancel(); return Task.CompletedTask; }, mode: BluetoothLinkWait.First).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException e) when (e.CancellationToken == stop.Token) { stopped = true; }
        check(stopped && reads == 0, "Cancellation during setup prevents another device status read");
    }

    private static void CheckSubscriptionLifetime(Action<bool, string> check)
    {
        var stale = new BluetoothNotificationLink();
        stale.BeginSubscription();
        check(!stale.TryActivate(deviceConnected: true, sessionClosed: true) && stale.Frames.Reader.Completion.IsCompleted &&
            !stale.TryActivate(deviceConnected: true, sessionClosed: false),
            "A closed session prevents activation even when the device still appears connected");
        var offline = new BluetoothNotificationLink();
        offline.BeginSubscription();
        check(!offline.TryActivate(deviceConnected: false, sessionClosed: false) && offline.Frames.Reader.Completion.IsCompleted,
            "An offline device cannot activate a subscription even before Windows flags its session as closed");

        var interrupted = new BluetoothNotificationLink();
        interrupted.BeginSubscription();
        interrupted.Drop();
        check(!interrupted.TryActivate(deviceConnected: true, sessionClosed: false) && !interrupted.IsActive && interrupted.Frames.Reader.Completion.IsCompleted,
            "A disconnect during subscription retires the stream even if Windows immediately reconnects");

        var current = new BluetoothNotificationLink();
        current.Drop(); // Initial discovery can start before Windows has connected.
        current.BeginSubscription();
        check(current.TryActivate(deviceConnected: true, sessionClosed: false) && current.IsActive, "An initially offline radio may activate after successful subscription");
        interrupted.Drop();
        check(!interrupted.Frames.Writer.TryWrite([1]) && current.Frames.Writer.TryWrite([2]) &&
            current.Frames.Reader.TryRead(out var message) && message is [2] && current.IsActive,
            "Late notifications and disconnects from a retired handle cannot affect the replacement link");
        check(current.Drop() && !current.IsActive && current.Frames.Reader.Completion.IsCompleted && !current.Drop(),
            "A write-side link loss wakes the receive loop once, including when a later status callback arrives");
        var stopped = new BluetoothNotificationLink();
        stopped.Close();
        stopped.BeginSubscription();
        check(!stopped.TryActivate(deviceConnected: true, sessionClosed: false), "Local teardown prevents an in-flight subscription from reopening the link");

        check(BluetoothFailure.HandleLost(new ObjectDisposedException("GATT")) &&
            BluetoothFailure.HandleLost(new COMException("Closed", unchecked((int)0x80000013))) &&
            BluetoothFailure.HandleLost(new COMException("Disconnected", unchecked((int)0x8007048F))) &&
            !BluetoothFailure.HandleLost(new COMException("Timeout", unchecked((int)0x800705B4))) &&
            !BluetoothFailure.HandleLost(new UnauthorizedAccessException()) &&
            !BluetoothFailure.HandleLost(new OperationCanceledException()),
            "Only known dead handles close the receive stream on a failed write");
    }

    private static BluetoothNotificationLink Open()
    {
        var link = new BluetoothNotificationLink();
        link.BeginSubscription();
        if (!link.TryActivate(deviceConnected: true, sessionClosed: false)) throw new InvalidOperationException();
        return link;
    }

    private static async Task CheckWriteLifetimeAsync(Action<bool, string> check)
    {
        var limit = TimeSpan.FromSeconds(2);
        var stalled = Open();
        var old = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        CancellationToken driver = default;
        var waiting = BluetoothWrite.WaitAsync(stalled, token =>
        {
            driver = token;
            writes++;
            return old.Task; // The driver ignores cancellation.
        }, default, TimeSpan.FromMilliseconds(20));
        try { await waiting.WaitAsync(limit).ConfigureAwait(false); }
        catch (TransportException) { }
        check(waiting.IsFaulted && driver.IsCancellationRequested && writes == 1 &&
            stalled.Frames.Reader.Completion.IsCompleted && !stalled.IsActive,
            "A stalled write has a deadline and retires its link without replaying the frame");

        var current = Open();
        var ack = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = BluetoothWrite.WaitAsync(current, _ => ack.Task, default);
        old.SetResult(1);
        check(!next.IsCompleted && current.IsActive, "A late driver completion cannot confirm a new write");
        ack.SetResult(2);
        check(await next.WaitAsync(limit).ConfigureAwait(false) == 2 && current.IsActive,
            "A healthy write keeps the current subscription");

        using var cancel = new CancellationTokenSource();
        var delayed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = BluetoothWrite.WaitAsync(current, _ => delayed.Task, cancel.Token);
        cancel.Cancel();
        try { await sending.WaitAsync(limit).ConfigureAwait(false); }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token) { }
        check(sending.IsCanceled && !current.IsActive, "Cancellation after dispatch retires an uncertain write");
        delayed.SetException(new IOException("Late driver fault"));

        var active = Open();
        var skipped = BluetoothWrite.WaitAsync(active, _ => Task.FromResult(++writes), cancel.Token);
        try { await skipped.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        check(skipped.IsCanceled && active.IsActive && writes == 1,
            "Cancellation before dispatch leaves the working link alone");
        var blocked = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var onDrop = BluetoothWrite.WaitAsync(active, _ => blocked.Task, default);
        active.Drop();
        try { await onDrop.WaitAsync(limit).ConfigureAwait(false); }
        catch (TransportException) { }
        check(onDrop.IsFaulted && !blocked.Task.IsCompleted, "A dropped link interrupts a blocked write immediately");
        blocked.SetResult(0);
    }

    private static async Task CheckActiveStatusAsync(Action<bool, string> check)
    {
        var current = Open();
        static Task Tick(TimeSpan _, CancellationToken ct) => Task.CompletedTask;
        int samples = 0, reads = 0;
        Task<bool> ReadNotify(CancellationToken _) { reads++; return Task.FromResult(true); }
        var flicker = Open();
        var observed = await flicker.CheckDisconnectAsync(() => true, () => ++samples >= 5, ReadNotify, Tick)
            .ConfigureAwait(false);
        check(observed == BluetoothStatusCheck.Confirmed && samples == 6 && reads == 1 && flicker.IsActive,
            "A late Windows device recovery with an active UART session reads Notify exactly once");
        var offline = Open();
        check(await offline.CheckDisconnectAsync(() => true, () => false, ReadNotify, Tick).ConfigureAwait(false)
            == BluetoothStatusCheck.Lost && !offline.IsActive && reads == 1,
            "A persistent device disconnect fails closed without reading a disconnected radio");
        var closed = Open();
        check(await closed.CheckDisconnectAsync(() => false, () => true, ReadNotify, Tick).ConfigureAwait(false)
            == BluetoothStatusCheck.Lost && reads == 1, "A closed UART session is never probed");
        var missingNotify = Open();
        check(await missingNotify.CheckDisconnectAsync(() => true, () => true, _ => Task.FromResult(false), Tick)
            .ConfigureAwait(false) == BluetoothStatusCheck.Lost && !missingNotify.IsActive,
            "A reconnected device with a missing notification subscription needs a new session");
        var switched = Open();
        bool same = true;
        check(await switched.CheckDisconnectAsync(() => same, () => true, _ =>
        {
            same = false;
            return Task.FromResult(true);
        }, Tick).ConfigureAwait(false) == BluetoothStatusCheck.Lost && !switched.IsActive,
            "A positive Notify read cannot admit writes to a replacement subscription");
        var shutdown = Open();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checking = shutdown.CheckDisconnectAsync(() => true, () => true, ReadNotify, (_, _) => resume.Task);
        var blocked = shutdown.CanWriteAsync(default).AsTask();
        check(!blocked.IsCompleted, "Writes pause while device and GATT state disagree");
        shutdown.Close();
        resume.SetResult();
        check(!await blocked.ConfigureAwait(false) && await checking.ConfigureAwait(false) == BluetoothStatusCheck.Ignored &&
            reads == 1, "Closing during the device grace period cancels writes without probing a stale handle");

        var probe = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var verification = current.VerifyAsync(_ => probe.Task);
        var waiting = current.CanWriteAsync(default).AsTask();
        check(!waiting.IsCompleted && await current.VerifyAsync(_ => Task.FromResult(false)).ConfigureAwait(false) == BluetoothStatusCheck.Ignored,
            "Duplicate status callbacks share one verification and new writes wait");
        using var cancellation = new CancellationTokenSource();
        var cancelled = current.CanWriteAsync(cancellation.Token).AsTask();
        cancellation.Cancel();
        try { await cancelled.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        check(cancelled.IsCanceled && !waiting.IsCompleted, "Cancelling one writer does not release the other writers");
        probe.SetResult(true);
        check(await verification.ConfigureAwait(false) == BluetoothStatusCheck.Confirmed && await waiting.ConfigureAwait(false) &&
            current.IsActive && !current.Frames.Reader.Completion.IsCompleted,
            "A verified transient device status retains the original notification stream");

        probe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        verification = current.VerifyAsync(_ => probe.Task);
        waiting = current.CanWriteAsync(default).AsTask();
        current.Drop();
        check(!await waiting.ConfigureAwait(false), "A hard loss releases blocked writes immediately as failed");
        probe.SetResult(true);
        check(await verification.ConfigureAwait(false) == BluetoothStatusCheck.Ignored && !current.IsActive,
            "A late descriptor result cannot reactivate a closed GATT session");

        var missing = Open();
        check(await missing.VerifyAsync(_ => Task.FromResult(false)).ConfigureAwait(false) == BluetoothStatusCheck.Lost &&
            missing.Frames.Reader.Completion.IsCompleted, "Missing notifications trigger normal recovery");
        var stale = Open();
        check(await stale.VerifyAsync(_ => throw new ObjectDisposedException("GATT")).ConfigureAwait(false) == BluetoothStatusCheck.Lost &&
            !stale.IsActive, "A closed handle during verification triggers normal recovery");
        var stalled = Open();
        var hung = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        check(await stalled.VerifyAsync(_ => hung.Task, TimeSpan.FromMilliseconds(10)).ConfigureAwait(false) == BluetoothStatusCheck.TimedOut &&
            !await stalled.CanWriteAsync(default).ConfigureAwait(false), "Even an unresponsive Windows check cannot leave the link stuck");
    }

    private static void CheckBlankErrors(Action<bool, string> check)
    {
        var abort = new COMException("", unchecked((int)0x80004004));
        check(BluetoothFailure.RetrySubscription(abort, true, default) &&
            !BluetoothFailure.RetrySubscription(abort, false, default) &&
            !BluetoothFailure.RetrySubscription(abort, true, new CancellationToken(true)) &&
            !BluetoothFailure.RetrySubscription(new OperationCanceledException(), true, default),
            "Only a saved subscription interrupted by Windows can retry E_ABORT");
        var temporaryAbort = new BluetoothUnavailableException(BluetoothFailure.Fallback, inner: abort);
        check(Simulate([temporaryAbort]).Trace == "open cleanup retry delay open" &&
            SimulateRepair(temporaryAbort).Trace == "connect",
            "Aborted notification setup retries on a fresh handle without assuming a pairing failure");
        var blank = new COMException(" \t", unchecked((int)0x80004005));
        check(!BluetoothFailure.RetrySubscription(blank, true, default), "Unrelated COM errors stay terminal");
        var failure = Simulate([blank]);
        check(failure.Error is TransportException reported && reported.InnerException == blank &&
            !string.IsNullOrWhiteSpace(reported.Message) && failure.Trace == "open cleanup",
            "A blank Windows failure gives an actionable Bluetooth error without retrying");
        check(SimulateRepair(failure.Error).Trace == "connect",
            "An unexplained Windows error never prompts to remove the pairing");

        var privateError = new COMException("Private device or PIN", unchecked((int)0x80070005));
        check(BluetoothFailure.Diagnostic(privateError) == "COMException, HRESULT 0x80070005" &&
            !BluetoothFailure.NeedsMessage(privateError) && !BluetoothFailure.NeedsMessage(new OperationCanceledException("")),
            "Bluetooth diagnostics omit private text and leave cancellation and existing messages alone");

        foreach (var hr in new uint[] { 0x80000013, 0x8007048F, 0x800705B4 })
        {
            var temporary = new COMException("", unchecked((int)hr));
            var recovered = Simulate([temporary]);
            check(recovered.Error is null && recovered.Trace == "open cleanup retry delay open",
                $"Empty Bluetooth error 0x{hr:X8} still retries before displaying a fallback");
            var exhausted = Simulate([temporary, temporary, temporary]);
            check(exhausted.Error is TransportException final && final.InnerException == temporary &&
                !string.IsNullOrWhiteSpace(final.Message) && exhausted.Delays.Count == 2,
                $"Empty Bluetooth error 0x{hr:X8} keeps the Windows cause after the last retry");
        }

        blank.Data[BluetoothErrors.PairingKey] = true;
        var pairing = Simulate([new BluetoothUnavailableException("dropped", pairedLinkDropped: true), blank]);
        check(pairing.Error?.Data.Contains(BluetoothErrors.PairingKey) == true &&
            pairing.Trace == "open cleanup retry delay open cleanup" && SimulateRepair(pairing.Error).Trace == "connect",
            "Blank authentication failures keep PIN help without replacing a pairing after a prior drop");
    }

    private static void CheckRepair(Action<bool, string> check)
    {
        var dropped = new BluetoothUnavailableException("Link dropped", pairedLinkDropped: true);
        var offline = new BluetoothUnavailableException("Offline");
        var denied = new TransportException("Pairing rejected");
        var connected = SimulateRepair();
        check(connected.Result == true && connected.Trace == "connect",
            "A successful connection leaves the saved pairing alone");
        foreach (var error in new Exception[] { offline, denied, new OperationCanceledException() })
        {
            var failed = SimulateRepair(error);
            check(failed.Error == error && failed.Trace == "connect",
                $"Bluetooth propagates {error.GetType().Name} without prompting for repair");
        }

        var declined = SimulateRepair(dropped, accept: false);
        check(declined.Result == false && declined.Trace == "connect confirm",
            "Declining Bluetooth repair leaves the pairing intact");
        var cancelled = SimulateRepair(dropped, cancelAfterConfirm: true);
        check(cancelled.Error is OperationCanceledException && cancelled.Trace == "connect confirm",
            "Cancellation during confirmation prevents Bluetooth repair even if accepted");
        var broken = SimulateRepair(dropped, repairError: denied);
        check(broken.Error == denied && broken.Trace == "connect confirm repair",
            "A failed Bluetooth repair propagates without reconnecting");
        var repaired = SimulateRepair(dropped);
        check(repaired.Result == true && repaired.Trace == "connect confirm repair connect",
            "Bluetooth repair requires confirmation and reconnects once");
        var secondDrop = new BluetoothUnavailableException("Dropped again", pairedLinkDropped: true);
        var failedAgain = SimulateRepair(dropped, reconnectError: secondDrop);
        check(failedAgain.Error == secondDrop && failedAgain.Trace == "connect confirm repair connect",
            "A second paired link drop propagates without another repair prompt");
    }

    private static (bool? Result, Exception? Error, string Trace) SimulateRepair(Exception? initialError = null,
        bool accept = true, bool cancelAfterConfirm = false, Exception? repairError = null, Exception? reconnectError = null)
    {
        using var source = new CancellationTokenSource();
        var trace = new List<string>();
        Task Connect()
        {
            var failure = trace.Count == 0 ? initialError : reconnectError;
            trace.Add("connect");
            return failure is null ? Task.CompletedTask : Task.FromException(failure);
        }
        Task<bool> Confirm()
        {
            if (trace.Contains("confirm")) throw new InvalidOperationException("Repeated repair prompt");
            trace.Add("confirm");
            if (cancelAfterConfirm) source.Cancel();
            return Task.FromResult(accept);
        }
        Task Repair()
        {
            trace.Add("repair");
            return repairError is null ? Task.CompletedTask : Task.FromException(repairError);
        }
        bool? result = null;
        Exception? error = null;
        try { result = BluetoothRepair.RunAsync(Connect, Confirm, Repair, source.Token).GetAwaiter().GetResult(); }
        catch (Exception ex) { error = ex; }
        return (result, error, string.Join(" ", trace));
    }

    private static (Exception? Error, string Trace, List<TimeSpan> Delays) Simulate(Exception[] failures, bool cancelDelay = false)
    {
        using var source = new CancellationTokenSource();
        var trace = new List<string>();
        var delays = new List<TimeSpan>();
        int index = 0;
        Task Open(int attempt, CancellationToken token)
        {
            if (attempt != index + 1) throw new InvalidOperationException("Unexpected retry number");
            trace.Add("open");
            if (index == failures.Length) return Task.CompletedTask;
            var failure = failures[index++];
            if (failure is OperationCanceledException) source.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromException(failure);
        }
        Task Delay(TimeSpan duration, CancellationToken token)
        {
            trace.Add("delay");
            delays.Add(duration);
            if (cancelDelay) source.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        Exception? error = null;
        try
        {
            BluetoothConnectRetry.RunAsync(Open, () => { trace.Add("cleanup"); return Task.CompletedTask; },
                (_, _) => trace.Add("retry"), source.Token, Delay).GetAwaiter().GetResult();
        }
        catch (Exception ex) { error = ex; }
        return (error, string.Join(" ", trace), delays);
    }
}
