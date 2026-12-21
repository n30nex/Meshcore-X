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

    private const int SmallLeadSeconds = 60;
    private bool RestartOnly => Capabilities?.Version == BuzzerFirmware || ClockReading?.OffsetSeconds <= SmallLeadSeconds;

    private static void RequirePastBootTime(ContactFetchResult data)
    {
        // Even a contact inside the usual ±5s tolerance can leave the rebooted
        // clock ahead. Wait for a quiet interval instead of rewriting its date.
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (data.Contacts.Any(c => c.LastModified.ToUnixTimeSeconds() >= now))
            throw new InvalidOperationException(L.T("A recent contact would move the clock ahead again. Wait for its timestamp to pass and review again."));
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
        if (self.PublicKey.ToHex() != id || !SupportsClockRepair(await session.QueryDeviceAsync(ct).ConfigureAwait(false)))
            throw new InvalidOperationException(L.T("Radio identity or firmware changed. Repair stopped."));
        CheckRepairTarget(session, id, ct);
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
            var data = await session.GetContactsAsync(ct: ct).ConfigureAwait(false);
            CheckRepairTarget(session, id, ct);
            var future = FutureKeys(data, DateTimeOffset.UtcNow);
            if (RestartOnly) RequirePastBootTime(data);
            return new ClockRepairPlan(session, id, session.SelfInfo!.Name, data.Contacts, future);
        }, ct);
    }

    /// <summary>Called only after explicit confirmation of both the contact count and normal reboot.</summary>
    public async Task RepairClockAsync(ClockRepairPlan plan, IProgress<int>? progress = null, CancellationToken ct = default)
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
            if (!plan.Future.SetEquals(FutureKeys(data, now)) || !plan.Keys.SetEquals(data.Contacts.Select(c => c.Id)))
                throw new InvalidOperationException(L.T("The radio contact list changed. Review it again."));

            // A second time check is read-only, even if the radio is now behind.
            var radioTime = await session.GetTimeAsync(ct).ConfigureAwait(false);
            var pcSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var offset = radioTime.ToUnixTimeSeconds() - pcSeconds;
            if (offset <= RadioClock.ToleranceSeconds || pcSeconds <= Utilities.AdvertTimestamp.MinimumTimestamp ||
                pcSeconds > uint.MaxValue)
                throw new InvalidOperationException(L.T("The clock changed. Use normal sync first."));
            CheckRepairTarget(session, id, ct);
            if (plan.Affected > 0)
            {
                if (RestartOnly || offset <= SmallLeadSeconds)
                    throw new InvalidOperationException(L.T("Clock changed. Review again without editing contacts."));
                SaveClockContacts(data.Contacts);
            }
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

            // Finish a normal message drain before requesting a restart. An active queue
            // must not turn a clock fix into an unbounded wait.
            for (var n = 0; ; n++)
            {
                CheckRepairTarget(session, id, ct);
                if (await session.GetMessageAsync(ct: ct).ConfigureAwait(false) is MessageResult.NoMoreMessages) break;
                if (n >= 63) throw new InvalidOperationException(L.T("The radio is still receiving messages. Review again when it is quiet."));
            }
            await WaitForEventLoopIdleAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            var after = await session.GetContactsAsync(ct: ct).ConfigureAwait(false);
            if (FutureKeys(after, DateTimeOffset.UtcNow).Count > 0 ||
                !plan.Keys.SetEquals(after.Contacts.Select(c => c.Id)) ||
                after.Contacts.Any(c => stamps.TryGetValue(c.Id, out var expected) && c.LastModified != expected))
                throw new InvalidOperationException(L.T("Contacts changed during repair. Check the clock again. No restart was requested."));
            await VerifyIdentityAsync(session, id, ct).ConfigureAwait(false);
            if (plan.Affected == 0)
            {
                RequirePastBootTime(after);
                var live = await session.GetTimeAsync(ct).ConfigureAwait(false);
                CheckRepairTarget(session, id, ct);
                if (live.ToUnixTimeSeconds() - DateTimeOffset.UtcNow.ToUnixTimeSeconds() <= RadioClock.ToleranceSeconds)
                    throw new InvalidOperationException(L.T("The clock changed. Check again before restarting."));
            }
            // The official reboot command flushes pending contact writes first. No identity
            // operation, deletion, reset or automatic retry belongs in this flow.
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

    private void VerifyClockRepair(string id, ContactFetchResult result)
    {
        if (_clockCheckpoint is not { } expected || id != expected.RadioId || Session?.SelfInfo?.PublicKey.ToHex() != id) return;
        if (!result.HasCompleteSnapshot || !expected.Keys.IsSubsetOf(result.Contacts.Select(c => c.Id)))
            ClockRepairStatus = L.T("Some contacts could not be verified. Local records were kept.");
        else if (ClockReading?.WithinTolerance != true || FutureKeys(result, DateTimeOffset.UtcNow).Count != 0)
            ClockRepairStatus = L.T("The clock or contact times still need attention. No automatic repair will run.");
        else
        {
            ClockRepairStatus = L.F("Clock synced. Identity and {0} contacts verified.", expected.Keys.Count);
            _clockCheckpoint = null;
        }
        Notify(DataKind.Radio);
    }
}
