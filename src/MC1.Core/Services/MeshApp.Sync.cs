using Dapper;
using MC1.Core.Models;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>A contact cursor is a radio modification time. PC time only bounds what we can trust.</summary>
internal readonly record struct ContactCursor(DateTimeOffset? Prior, bool HasLocal, bool AllowPrune)
{
    // The companion returns contacts modified strictly after the requested second.
    // If the radio steps back to true time, include the overlap rather than
    // skipping contacts written in that interval. Never move the saved watermark.
    private int LeadSeconds { get; init; }
    public DateTimeOffset? Since => Prior is { } prior
        ? DateTimeOffset.FromUnixTimeSeconds(Math.Max(0, prior.ToUnixTimeSeconds() - 1 - LeadSeconds)) : null;

    public static ContactCursor Begin(long stored, int count, long latestLocal, DateTimeOffset now,
        int capacity, bool force, bool clockAhead, bool repairPending, bool recentSnapshot = false, long measuredOffset = 0)
    {
        var seconds = now.ToUnixTimeSeconds();
        // Check raw database values before converting them to a DateTimeOffset or a protocol uint.
        var valid = stored is > 0 and <= uint.MaxValue && stored <= seconds;
        var full = force || repairPending || !valid || (!recentSnapshot && capacity > 0 && count >= capacity);
        var safe = valid && !clockAhead && !repairPending && latestLocal <= seconds + RadioClock.ToleranceSeconds;
        return new(full ? null : DateTimeOffset.FromUnixTimeSeconds(stored), count > 0, full && safe)
        {
            LeadSeconds = clockAhead && measuredOffset is > RadioClock.ToleranceSeconds and <= RadioClock.SmallLeadSeconds
                ? (int)measuredOffset : 0
        };
    }

    public (long Watermark, bool Prune, bool Incomplete) Finish(ContactFetchResult result,
        DateTimeOffset now, bool protectContacts)
    {
        // Counts describe the complete table only for full reads. A normal delta can be empty.
        if (Prior is null && (!result.HasCompleteSnapshot || (HasLocal && result.Contacts.Count == 0)))
            return (0, false, true);

        var next = result.SafeWatermark(Prior, now)?.ToUnixTimeSeconds() ?? 0;
        var prune = AllowPrune && HasLocal && !protectContacts &&
            result.LastModified is { } end && end > DateTimeOffset.UnixEpoch && end <= now &&
            !result.Contacts.Any(c => c.LastModified.ToUnixTimeSeconds() > now.ToUnixTimeSeconds() + RadioClock.ToleranceSeconds);
        return (next, prune, false);
    }
}

public sealed partial class MeshApp
{
    private readonly SemaphoreSlim _contactSyncLock = new(1, 1);
    private (CancellationToken Session, long At) _lastFullRead;
    private readonly object _deltaSyncGate = new();
    private CancellationTokenSource? _deltaSyncCts;
    private volatile bool _initialSyncRunning;

    public bool IsInitialSyncRunning => _initialSyncRunning;

    /// <summary>
    /// When the catch-up of messages the radio queued while the app was away started (null when not catching up).
    /// The app counts as ready only after it; the status line shows "Syncing messages…" during it.
    /// </summary>
    public DateTimeOffset? MessageSyncStartedAt { get; private set; }

    /// <summary>When the last sync (on connecting, or a manual resync) failed with the link still up, and why.</summary>
    public DateTimeOffset? SyncFailedAt { get; private set; }
    public string? SyncFailure { get; private set; }

    internal void MarkSyncFailed(string reason)
    {
        SyncFailure = reason;
        SyncFailedAt = DateTimeOffset.UtcNow;
        try { StatusChanged?.Invoke(); } catch { /* ignore */ }
    }

    private void ClearSyncFailure()
    {
        SyncFailedAt = null;
        SyncFailure = null;
    }

    private async Task RunInitialSyncAsync(MeshCoreSession session, CancellationToken ct)
    {
        _initialSyncRunning = true;
        var completed = false;
        ClearSyncFailure();
        try
        {
            RxLog.Configure(RequireRadioId());
            // The phone can compare channel paths without requesting the radio's identity key.
            if (!OperatingSystem.IsAndroid())
            {
                try
                {
                    var key = await session.ExportPrivateKeyAsync(ct).ConfigureAwait(false);
                    RxLog.SetPrivateKey(key);
                }
                catch (Exception ex) { Log.Info("Sync", "Private key export unavailable (DM decoding in RX log disabled): " + ex.Message); }
            }

            SetSync(new SyncProgress("Contacts", 0, 0));
            await SyncContactsAsync(force: false, ct).ConfigureAwait(false);

            SetSync(new SyncProgress("Channels", 0, Capabilities?.MaxChannels ?? 0));
            try { await Channels.SyncAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn("Sync", "Channel sync incomplete: " + ex.Message); }

            ct.ThrowIfCancellationRequested();
            if (!session.IsRunning || !session.Transport.IsConnected)
                throw new MeshCoreException(MeshCoreErrorKind.ConnectionLost);
            MessageSyncStartedAt = DateTimeOffset.UtcNow;
            SetSync(new SyncProgress("Messages", 0, 0));
            var count = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                MessageResult r;
                try { r = await session.GetMessageAsync(ct: ct).ConfigureAwait(false); }
                catch (MeshCoreException ex) when (ex.Kind == MeshCoreErrorKind.Timeout) { Log.Warn("Sync", "Message poll timed out"); break; }
                if (r is MessageResult.NoMoreMessages) break;
                count++;
                SetSync(new SyncProgress("Messages", count, 0));
            }
            // Let the event loop persist everything that was fetched.
            await WaitForEventLoopIdleAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            completed = !ct.IsCancellationRequested && session.IsRunning;
            Log.Info("Sync", $"Initial sync complete ({count} queued messages)");
        }
        finally
        {
            FinishSyncAlerts(completed);
            MessageSyncStartedAt = null;
            // Open chats re-check their unread count now that the backlog is in (and place their "New messages" line).
            Notify(DataKind.Conversations);
        }
    }

    /// <summary>Synchronises the local contact list with the radio's contact table.</summary>
    /// <param name="force">Full re-fetch. Only a complete, trusted snapshot may prune local contacts.</param>
    public Task SyncContactsAsync(bool force, CancellationToken ct = default) =>
        SyncContactsAsync(force, ct, backgroundSession: null);

    private async Task SyncContactsAsync(bool force, CancellationToken ct, CancellationToken? backgroundSession)
    {
        var session = RequireSession();
        var lifetime = _sessionCts!.Token;
        var radioId = RequireRadioId();
        void CheckSession()
        {
            ct.ThrowIfCancellationRequested();
            if (Session != session || !session.IsRunning || RadioId != radioId)
                throw new MeshCoreException(MeshCoreErrorKind.ConnectionLost);
        }

        await _contactSyncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckSession();
            // A new advert can supersede a scheduled refresh while waiting for this
            // lock. Once a stream starts, only session teardown should interrupt it.
            // Abandoning an active stream leaves replies for the next command.
            if (backgroundSession is { } active)
            {
                if (active != lifetime || active.IsCancellationRequested) return;
                ct = active;
            }
            // Get the cursor, capacity and highest local modification in one read, without
            // loading or sorting every contact and public key for each incremental refresh.
            (long Stored, int Capacity, int Count, long Latest) local;
            using (var db = Db.Open())
                local = db.QuerySingle<(long, int, int, long)>("""
                    SELECT r.LastContactSync, r.MaxContacts, COUNT(c.RadioId), COALESCE(MAX(c.LastModified), 0)
                    FROM Radios r LEFT JOIN Contacts c ON c.RadioId = r.Id
                    WHERE r.Id = @radioId GROUP BY r.Id
                    """, new { radioId });
            // At capacity a full read detects silent evictions. Keep this on connect,
            // manual sync and periodically, without rereading every row per advert.
            var recent = backgroundSession.HasValue && backgroundSession == _lastFullRead.Session &&
                Environment.TickCount64 - _lastFullRead.At < 300_000;
            var cursor = ContactCursor.Begin(local.Stored, local.Count, local.Latest, DateTimeOffset.UtcNow,
                local.Capacity, force, IsRadioClockAhead, ClockRepairPending, recent, ClockReading?.OffsetSeconds ?? 0);
            var since = cursor.Since;
            if (since is null) _lastFullRead = default;
            var result = await session.GetContactsAsync(since, ct).ConfigureAwait(false);
            CheckSession();
            var now = DateTimeOffset.UtcNow;
            var decision = cursor.Finish(result, now, IsRadioClockAhead || ClockRepairPending ||
                (since is null && PendingConfig.ProtectsContacts(radioId)));
            Db.SaveSyncedContacts(radioId, result.Contacts, now);
            CheckSession();
            if (decision.Prune)
            {
                var removed = Db.PruneContacts(radioId, result.Contacts.Select(c => c.PublicKey).ToList());
                if (removed.Count > 0) Log.Info("Sync", $"Pruned {removed.Count} contacts no longer on the radio");
            }
            if (decision.Incomplete)
            {
                session.Contacts.RequireFullRefresh();
                Log.Warn("Sync", "Incomplete contact snapshot. Kept local contacts and requested a full refresh.");
            }
            CheckSession();
            if (decision.Watermark != local.Stored) Db.SetContactWatermark(radioId, decision.Watermark);
            if (Radio is { } current && current.Id == radioId && Session == session)
                current.LastContactSync = decision.Watermark;
            if (since is null && !decision.Incomplete && decision.Watermark > 0)
                _lastFullRead = (lifetime, Environment.TickCount64);
            if (ClockRepairPending && since is null)
            {
                await VerifyClockRepairAsync(session, radioId, result, ct).ConfigureAwait(false);
                CheckSession();
            }
            Log.Info("Sync", $"Contacts synced: {result.Contacts.Count} {(since is null ? "(full)" : "(incremental)")}");
            RxLog.RefreshContactKeys();
            Notify(DataKind.Contacts);
            Notify(DataKind.Conversations);
        }
        finally { _contactSyncLock.Release(); }
    }

    /// <summary>
    /// Runs a contact change that reads the radio and saves the result (favourite, discovered path) one at a time with
    /// contact syncs, so an older sync snapshot can't be saved over the newer change.
    /// </summary>
    internal async Task<T> RunContactOperationAsync<T>(Func<Task<T>> operation, CancellationToken ct = default)
    {
        await _contactSyncLock.WaitAsync(ct).ConfigureAwait(false);
        try { return await operation().ConfigureAwait(false); }
        finally { _contactSyncLock.Release(); }
    }

    /// <summary>Debounced incremental contact sync triggered by adverts and path updates.</summary>
    internal void ScheduleDeltaContactSync(TimeSpan? delay = null)
    {
        if (_initialSyncRunning || _sessionCts is not { } life) return;
        CancellationTokenSource cts;
        lock (_deltaSyncGate)
        {
            if (_sessionCts != life || life.IsCancellationRequested) return;
            _deltaSyncCts?.Cancel();
            _deltaSyncCts = cts = new CancellationTokenSource();
        }
        var wait = delay ?? TimeSpan.FromSeconds(5);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(wait, cts.Token).ConfigureAwait(false);
                if (!IsConnected || _sessionCts != life) return;
                await SyncContactsAsync(force: false, cts.Token, life.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn("Sync", "Delta contact sync failed: " + ex.Message); }
            finally
            {
                lock (_deltaSyncGate)
                {
                    if (_deltaSyncCts == cts) _deltaSyncCts = null;
                }
                cts.Dispose();
            }
        });
    }

    /// <summary>Full manual resync (clock, contacts, channels and queued messages).</summary>
    public async Task ResyncAsync(CancellationToken ct = default)
    {
        var session = RequireSession();
        SetStatus(LinkStatus.Syncing, L.T("Resyncing…"));
        ClearSyncFailure();
        try
        {
            // Refresh the clock before deciding whether the contact cursor is
            // trustworthy. Normal sync cannot restart the radio or edit contacts.
            await SyncDeviceTimeAsync(session, ct).ConfigureAwait(false);
            if (Session != session || !session.IsRunning)
                throw new MeshCoreException(MeshCoreErrorKind.ConnectionLost);
            SetSync(new SyncProgress("Contacts", 0, 0));
            await SyncContactsAsync(force: true, ct).ConfigureAwait(false);
            SetSync(new SyncProgress("Channels", 0, 0));
            await Channels.SyncAsync(ct).ConfigureAwait(false);
            session.RequestMessageDrain();
            LastSyncRadioId = RadioId;
            LastSyncAt = DateTimeOffset.Now;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && session.IsRunning)
        {
            MarkSyncFailed(ex.Message);
            throw;
        }
        finally
        {
            SetSync(null);
            SetStatus(Session is { IsRunning: true } ? LinkStatus.Ready : LinkStatus.Disconnected, CurrentTarget?.Describe());
        }
    }
}
