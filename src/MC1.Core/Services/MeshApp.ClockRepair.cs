using System.Diagnostics;
using System.Text.Json;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>A one-use review tied to the live session, never to a display name or an offline profile.</summary>
public sealed class ClockRepairPlan
{
    internal ClockRepairPlan(MeshCoreSession session, string id, string name, IReadOnlyList<MeshContact> contacts,
        HashSet<string> future)
    {
        Session = session;
        RadioId = id;
        Name = name;
        Keys = contacts.Select(c => c.Id).ToHashSet();
        Future = future;
    }

    internal MeshCoreSession Session { get; }
    internal string RadioId { get; }
    internal HashSet<string> Keys { get; }
    internal HashSet<string> Future { get; }
    internal long Created { get; } = Stopwatch.GetTimestamp();
    internal int Used;
    public string Name { get; }
    public int Total => Keys.Count;
    public int Affected => Future.Count;
}

public sealed partial class MeshApp
{
    public RadioClockResult? ClockReading { get; private set; }
    public bool IsRadioClockAhead => ClockReading?.OffsetSeconds > RadioClock.ToleranceSeconds;
    public string? ClockRepairStatus { get; private set; }
    // Only the session carrying the confirmed restart may initiate recovery.
    // Keep the verification data until we have read the same companion again.
    private sealed record ClockCheckpoint(string RadioId, HashSet<string> Keys, ConnectionTarget? Target);
    private MeshCoreSession? _restartingForClock;
    private long _restartRequestedAt;

    private bool AwaitingClockRestart(MeshCoreSession session) =>
        ReferenceEquals(Volatile.Read(ref _restartingForClock), session) &&
        Stopwatch.GetElapsedTime(_restartRequestedAt) < TimeSpan.FromSeconds(30) &&
        ClockRepairPending && _clockCheckpoint?.Target == CurrentTarget;
    private ClockCheckpoint? _clockCheckpoint;
    private bool ClockRepairPending => _clockCheckpoint is { } check && check.RadioId == RadioId;

    // Both verified builds boot from the newest contact time + 1 second.
    // The buzzer build is eligible only for restart without contact edits.
    private const string BuzzerFirmware = "v1.19.0-a292187-bz";
    private static bool SupportsClockRepair(DeviceCapabilities? caps) =>
        caps is { Model: "Seeed Tracker T1000-E", FirmwareVersion: 14,
            Version: "v1.19.0-a292187" or BuzzerFirmware };

    private const int SmallLeadSeconds = RadioClock.SmallLeadSeconds;
    private bool RestartOnly => Capabilities?.Version == BuzzerFirmware || ClockReading?.OffsetSeconds <= SmallLeadSeconds;

    // Firmware boots one second after the newest contact. A radio running a few
    // seconds fast may have stamped a fresh advert ahead of our clock. Let time
    // catch up without touching that contact or guessing at the boot time.
    internal static int BootDelaySeconds(ContactFetchResult data, DateTimeOffset now)
    {
        if (data.Contacts.Count == 0) return 0;
        var seconds = data.Contacts.Max(c => c.LastModified.ToUnixTimeSeconds()) + 1 - now.ToUnixTimeSeconds();
        if (seconds > SmallLeadSeconds + 1)
            throw new InvalidOperationException(L.T("A contact is more than a minute ahead. Check your local time and review again later."));
        return (int)Math.Max(0, seconds);
    }

    public bool CanRepairClock => IsReady && IsRadioClockAhead && SupportsClockRepair(Capabilities)
        && SyncFailedAt == null && !IsInitialSyncRunning && RadioId is { } id && !PendingConfig.ProtectsContacts(id);

    internal async Task<RadioClockResult> CheckClockAsync(MeshCoreSession session, bool automatic, CancellationToken ct)
    {
        var reading = await RadioClock.SyncAsync(session, automatic, ct).ConfigureAwait(false);
        if (Session == session && session.IsRunning)
        {
            ClockReading = reading;
            if (!reading.WithinTolerance) ClockRepairStatus = null;
            Notify(DataKind.Radio);
        }
        return reading;
    }

    private void CheckRepairTarget(MeshCoreSession session, string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!CanRepairClock || Session != session || RadioId != id || session.SelfInfo?.PublicKey.ToHex() != id)
            throw new InvalidOperationException(L.T("The radio or clock changed. Check it again before repairing."));
    }

    private async Task VerifyIdentityAsync(MeshCoreSession session, string id, CancellationToken ct)
    {
        CheckRepairTarget(session, id, ct);
        var self = await session.SendAppStartAsync(ct).ConfigureAwait(false);
        if (self.PublicKey.ToHex() != id)
            throw new InvalidOperationException(L.T("Radio identity or firmware changed. Repair stopped."));
        var caps = await session.QueryDeviceAsync(ct).ConfigureAwait(false);
        if (!SupportsClockRepair(caps) || caps.Version != Capabilities?.Version)
            throw new InvalidOperationException(L.T("Radio identity or firmware changed. Repair stopped."));
        CheckRepairTarget(session, id, ct);
    }

    // Review is read-only. A stale warning must never trap the user in a
    // restart flow after either clock has already been corrected.
    private async Task<(long PcSeconds, long Offset)> VerifyLeadAsync(MeshCoreSession session, string id, CancellationToken ct)
    {
        var (initial, offset, at) = await RadioClock.MeasureAsync(session.GetTimeAsync, () => DateTimeOffset.UtcNow, ct)
            .ConfigureAwait(false);
        CheckRepairTarget(session, id, ct);
        var seconds = at.ToUnixTimeSeconds();
        if (seconds <= Utilities.AdvertTimestamp.MinimumTimestamp || seconds > uint.MaxValue)
            throw new InvalidOperationException(L.T("Check your local time before repairing the clock."));
        var reading = new RadioClockResult(initial, offset, false);
        ClockReading = reading;
        Notify(DataKind.Radio);
        if (offset <= RadioClock.ToleranceSeconds)
            throw new InvalidOperationException(reading.WithinTolerance
                ? L.T("The clock is already in sync.") : L.T("The radio is now behind. Use normal sync."));
        return (seconds, offset);
    }

    private static HashSet<string> FutureKeys(ContactFetchResult data, DateTimeOffset now)
    {
        if (!data.HasCompleteSnapshot || data.Contacts.Any(c => c.PublicKey.Length != 32))
            throw new InvalidOperationException(L.T("Incomplete radio contact list. Try again with a stable connection."));
        return data.Contacts.Where(c => c.LastModified > now.AddSeconds(RadioClock.ToleranceSeconds))
            .Select(c => c.Id).ToHashSet();
    }

    /// <summary>Read the device, including on a first connection with an empty PC database. No writes.</summary>
    public Task<ClockRepairPlan> ReviewClockRepairAsync(CancellationToken ct = default)
    {
        var session = RequireSession();
        var id = RequireRadioId();
        return RunContactOperationAsync(async () =>
        {
            await VerifyIdentityAsync(session, id, ct).ConfigureAwait(false);
            await VerifyLeadAsync(session, id, ct).ConfigureAwait(false);
            var data = await session.GetContactsAsync(ct: ct).ConfigureAwait(false);
            CheckRepairTarget(session, id, ct);
            var now = DateTimeOffset.UtcNow;
            var future = FutureKeys(data, now);
            if (RestartOnly)
            {
                BootDelaySeconds(data, now); // Reject dates too far ahead before offering a restart.
                future.Clear(); // A restart-only confirmation never authorizes contact writes.
            }
            return new ClockRepairPlan(session, id, session.SelfInfo!.Name, data.Contacts, future);
        }, ct);
    }

    /// <summary>Called only after explicit confirmation of both the contact count and normal reboot.</summary>
    public async Task RepairClockAsync(ClockRepairPlan plan, IProgress<int>? progress = null,
        CancellationToken ct = default, IProgress<int>? waiting = null)
    {
        if (Interlocked.Exchange(ref plan.Used, 1) != 0 || Stopwatch.GetElapsedTime(plan.Created) > TimeSpan.FromMinutes(2))
            throw new InvalidOperationException(L.T("Review the current radio again."));
        var session = plan.Session;
        var id = plan.RadioId;
        await RunContactOperationAsync(async () =>
        {
            await VerifyIdentityAsync(session, id, ct).ConfigureAwait(false);
            var data = await session.GetContactsAsync(ct: ct).ConfigureAwait(false);
            var now = DateTimeOffset.UtcNow;
            var future = FutureKeys(data, now);
            if ((plan.Affected > 0 && !plan.Future.SetEquals(future)) || !plan.Keys.SetEquals(data.Contacts.Select(c => c.Id)))
                throw new InvalidOperationException(L.T("The radio contact list changed. Review it again."));

            var (pcSeconds, offset) = await VerifyLeadAsync(session, id, ct).ConfigureAwait(false);
            var waitBudget = SmallLeadSeconds + 1;
            async Task WaitForBootTimeAsync(int seconds)
            {
                if (seconds == 0) return;
                if (seconds > waitBudget)
                    throw new InvalidOperationException(L.T("A new contact time would put the clock ahead again. Review again when quiet."));
                waitBudget -= seconds;
                CheckRepairTarget(session, id, ct);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _sessionCts!.Token);
                // Share one countdown budget across fresh adverts. A wall-clock
                // adjustment cannot extend the wait or bypass the live checks.
                var end = Environment.TickCount64 + seconds * 1000L;
                while (true)
                {
                    var remaining = end - Environment.TickCount64;
                    if (remaining <= 0) break;
                    waiting?.Report((int)((remaining + 999) / 1000));
                    await Task.Delay((int)Math.Min(remaining, 1000), stop.Token).ConfigureAwait(false);
                    CheckRepairTarget(session, id, ct);
                }
                waiting?.Report(0);
            }
            if (plan.Affected > 0)
            {
                if (RestartOnly || offset <= SmallLeadSeconds)
                    throw new InvalidOperationException(L.T("Clock changed. Review again without editing contacts."));
                SaveClockContacts(data.Contacts);
            }
            else await WaitForBootTimeAsync(BootDelaySeconds(data, DateTimeOffset.UtcNow)).ConfigureAwait(false);
            // Invalidate before the first command so a lost link or interrupted batch cannot
            // leave an old future cursor in charge of the next sync.
            Db.SetContactWatermark(id, 0);
            if (Radio?.Id == id) Radio.LastContactSync = 0;
            var done = 0;
            // Preserve relative age where possible: firmware uses lastmod to choose the oldest
            // non-favourite. Boot adds one second to the newest timestamp.
            var stamps = new Dictionary<string, DateTimeOffset>();
            foreach (var c in data.Contacts.Where(c => plan.Future.Contains(c.Id)))
            {
                CheckRepairTarget(session, id, ct);
                var corrected = Math.Clamp(c.LastModified.ToUnixTimeSeconds() - offset,
                    Utilities.AdvertTimestamp.MinimumTimestamp, pcSeconds - 1);
                var stamp = DateTimeOffset.FromUnixTimeSeconds(corrected);
                await session.RepairContactTimestampAsync(c, stamp, ct).ConfigureAwait(false);
                stamps.Add(c.Id, stamp);
                progress?.Report(++done);
            }

            // An advert can update a known contact while the countdown runs. Only
            // restart-only plans may wait again. Never repeat a write or reboot.
            var drained = 0;
            for (var pass = 0; ; pass++)
            {
                while (true)
                {
                    CheckRepairTarget(session, id, ct);
                    if (await session.GetMessageAsync(ct: ct).ConfigureAwait(false) is MessageResult.NoMoreMessages) break;
                    if (++drained >= 64) throw new InvalidOperationException(L.T("The radio is still receiving messages. Review again when it is quiet."));
                }
                await WaitForEventLoopIdleAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                var after = await session.GetContactsAsync(ct: ct).ConfigureAwait(false);
                var futureAfter = FutureKeys(after, DateTimeOffset.UtcNow);
                if ((plan.Affected > 0 && futureAfter.Count > 0) ||
                    !plan.Keys.SetEquals(after.Contacts.Select(c => c.Id)) ||
                    after.Contacts.Any(c => stamps.TryGetValue(c.Id, out var expected) && c.LastModified != expected))
                    throw new InvalidOperationException(L.T("Contacts changed during repair. Check the clock again. No restart was requested."));
                await VerifyIdentityAsync(session, id, ct).ConfigureAwait(false);
                if (plan.Affected > 0) break;
                await VerifyLeadAsync(session, id, ct).ConfigureAwait(false);
                var delay = BootDelaySeconds(after, DateTimeOffset.UtcNow);
                if (delay == 0) break;
                if (pass >= 2)
                    throw new InvalidOperationException(L.T("A new contact time would put the clock ahead again. Review again when quiet."));
                await WaitForBootTimeAsync(delay).ConfigureAwait(false);
            }
            // The official reboot command flushes pending contact writes first. No identity
            // operation, deletion, reset or automatic retry belongs in this flow.
            CheckRepairTarget(session, id, ct);
            _clockCheckpoint = new(id, plan.Keys, CurrentTarget);
            _restartRequestedAt = Stopwatch.GetTimestamp();
            Volatile.Write(ref _restartingForClock, session);
            try { await session.RebootAsync(ct).ConfigureAwait(false); }
            catch
            {
                Interlocked.CompareExchange(ref _restartingForClock, null, session);
                throw;
            }
            return true;
        }, ct).ConfigureAwait(false);
    }

    private static void SaveClockContacts(IReadOnlyList<MeshContact> contacts)
    {
        // Standard contacts-only import format. No identity, PIN, channels, logs or chat.
        var config = new NodeConfigFile { Contacts = contacts.Select(NodeConfigService.ContactConfig).ToList() };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config, NodeConfigService.JsonOptions);
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.Root, "ClockBackups"));
        var file = Path.Combine(folder.FullName, $"Contacts-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes))
            throw new IOException(L.T("The contact backup could not be verified. Repair cancelled."));
    }

    private void LoadClockCheck(string id)
    {
        if (_clockCheckpoint is { } expected && expected.Target == CurrentTarget && expected.RadioId != id)
            ClockRepairStatus = L.T("Radio identity changed. Clock repair could not be verified.");
    }

    private async Task VerifyClockRepairAsync(MeshCoreSession session, string id, ContactFetchResult result, CancellationToken ct)
    {
        if (_clockCheckpoint is not { } expected || id != expected.RadioId || Session != session ||
            session == Volatile.Read(ref _restartingForClock) || session.SelfInfo?.PublicKey.ToHex() != id) return;
        if (!result.HasCompleteSnapshot || !expected.Keys.IsSubsetOf(result.Contacts.Select(c => c.Id)))
            ClockRepairStatus = L.T("Some contacts could not be verified. Local records were kept.");
        else
        {
            // Startup samples the clock before contacts. Read again after the
            // full transfer so a stale sample cannot certify a drifting clock.
            RadioClockResult? verified = null;
            try
            {
                var (initial, offset, _) = await RadioClock.MeasureAsync(session.GetTimeAsync, () => DateTimeOffset.UtcNow, ct)
                    .ConfigureAwait(false);
                verified = ClockReading is { } reading ? reading with { OffsetSeconds = offset } : new(initial, offset, false);
                Log.Info("Connection", $"Clock repair readback after contact sync: {offset} s");
            }
            catch (MeshCoreException ex) when (ex.Kind != MeshCoreErrorKind.ConnectionLost)
            {
                Log.Warn("Connection", $"Clock repair readback unavailable: {ex.Kind}");
            }
            ct.ThrowIfCancellationRequested();
            if (Session != session || !session.IsRunning || _clockCheckpoint != expected || RadioId != id) return;
            ClockReading = verified;
            if (verified?.WithinTolerance != true || FutureKeys(result, DateTimeOffset.UtcNow).Count != 0)
                ClockRepairStatus = L.T("The clock or contact times still need attention. No automatic repair will run.");
            else
            {
                ClockRepairStatus = L.F("Clock synced. Identity and {0} contacts verified.", expected.Keys.Count);
                _clockCheckpoint = null;
            }
        }
        Notify(DataKind.Radio);
    }
}
