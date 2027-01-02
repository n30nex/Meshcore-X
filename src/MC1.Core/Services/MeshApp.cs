using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Simulation;
using MeshCore;

namespace MC1.Core.Services;

public enum LinkStatus { Disconnected, Connecting, Syncing, Ready, Reconnecting, Failed }

public enum DataKind { Contacts, Conversations, Messages, Channels, Rooms, RoomMessages, RxLog, Discovered, Radio, Reactions, Repeats, Sessions, TracePaths, Snapshots }

public sealed record DataChange(DataKind Kind, string? Key = null, string? ItemId = null);

/// <param name="Phase">"Contacts", "Channels" or "Messages" (an identifier; use <see cref="Description"/> to show it).</param>
public sealed record SyncProgress(string Phase, int Current, int Total)
{
    /// <summary>The status line for this phase ("Syncing contacts…"), in the app's language.</summary>
    public string Description => Phase switch
    {
        "Contacts" => L.T("Syncing contacts…"),
        "Channels" => L.T("Syncing channels…"),
        "Messages" => L.T("Syncing messages…"),
        _ => L.T("Syncing…"),
    };
}

/// <summary>
/// The application core: owns the database, settings, the live radio session and all services.
/// Equivalent of the iOS ServiceContainer + ConnectionManager + SyncCoordinator.
/// </summary>
public sealed partial class MeshApp : IAsyncDisposable
{
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _reconnectCts;
    private Task? _eventLoop;
    private Timer? _batteryTimer;
    private long _lastInbound;
    private long _lastBattery;
    private int _checkingLink;
    private readonly SemaphoreSlim _wakeSignal = new(0, 1);
    private volatile bool _userDisconnect;
    internal bool RetryBluetoothStartup { get; set; } = OperatingSystem.IsWindows();

    public MeshApp(string? dataRoot = null, INotifier? notifier = null, SettingsStore? startupSettings = null)
    {
        if (dataRoot is not null) AppPaths.Root = dataRoot;
        AppPaths.EnsureRoot();
        Log = new AppLog();
        // Windows picks its renderer before creating the application. Reuse that
        // read only for the same profile, including when a test overrides the root.
        Settings = startupSettings is { IsActiveProfile: true } ? startupSettings : new SettingsStore(AppPaths.Settings);
        Log.DebugEnabled = Settings.Current.DebugLogging;
        Log.PruneOldFiles();
        Secrets = new SecretStore(AppPaths.Secrets);
        Db = new AppDatabase(AppPaths.Database);
        Notifier = notifier ?? new NullNotifier();
        Messages = new MessageService(this);
        Contacts = new ContactService(this);
        Channels = new ChannelService(this);
        Pictures = new SstvService(this);
        Remote = new RemoteNodeService(this);
        Rooms = new RoomService(this);
        RxLog = new RxLogService(this);
        Device = new DeviceService(this);
        Tools = new ToolsService(this);
        NodeConfig = new NodeConfigService(this);
        Backup = new BackupService(this);
        PendingConfig = new PendingConfigService(this);
        TextRules = new TextRulesService(this);
        DataChanged += RevokeRemoteCliWhenBlocked;
        Log.Info("App", $"MeshCore-XCAN started. Data folder: {AppPaths.Root}");
    }

    public AppLog Log { get; }
    public SettingsStore Settings { get; }
    public SecretStore Secrets { get; }
    public AppDatabase Db { get; }
    public INotifier Notifier { get; set; }

    public MessageService Messages { get; }
    public ContactService Contacts { get; }
    public ChannelService Channels { get; }
    public SstvService Pictures { get; }
    public RemoteNodeService Remote { get; }
    public RoomService Rooms { get; }
    public RxLogService RxLog { get; }
    public DeviceService Device { get; }
    public ToolsService Tools { get; }
    public NodeConfigService NodeConfig { get; }
    public BackupService Backup { get; }
    /// <summary>Radio settings/channels/contacts restored while disconnected, written when that radio connects.</summary>
    public PendingConfigService PendingConfig { get; }
    /// <summary>Blocks &amp; filters: word or phrase rules that hide incoming messages.</summary>
    public TextRulesService TextRules { get; }

    /// <summary>Factory for Bluetooth transports (provided by the Windows layer).</summary>
    public Func<ConnectionTarget, IMeshTransport>? BluetoothTransportFactory { get; set; }

    /// <summary>Overrides the demo radio (tests use a deterministic, quiet simulator).</summary>
    public Func<IMeshTransport>? SimulatorFactory { get; set; }

    public MeshCoreSession? Session { get; private set; }
    public ConnectionTarget? CurrentTarget { get; private set; }
    public RadioRecord? Radio { get; private set; }
    public SelfInfo? SelfInfo => Session?.SelfInfo ?? _lastSelfInfo;
    private SelfInfo? _lastSelfInfo;
    public DeviceCapabilities? Capabilities { get; private set; }
    public BatteryInfo? Battery { get; private set; }
    public LinkStatus Status { get; private set; } = LinkStatus.Disconnected;
    public string? StatusDetail { get; private set; }
    public SyncProgress? Sync { get; private set; }
    public bool ContactsFull { get; private set; }
    public DateTimeOffset? LastSyncAt { get; private set; }
    public string? LastSyncRadioId { get; private set; }
    public ConnectionTarget? ReconnectTarget => Radio is null ? Settings.Current.LastConnection : StoredLastConnection(Radio);

    public string? RadioId => Radio?.Id;
    public bool IsReady => Status == LinkStatus.Ready && Session is { IsRunning: true };
    public bool IsConnected => Session is { IsRunning: true } && Status is LinkStatus.Ready or LinkStatus.Syncing;
    public string SelfName => SelfInfo?.Name ?? Radio?.Name ?? "";

    public event Action? StatusChanged;
    public event Action<DataChange>? DataChanged;

    public void Notify(DataKind kind, string? key = null, string? itemId = null)
    {
        try { DataChanged?.Invoke(new DataChange(kind, key, itemId)); }
        catch (Exception ex) { Log.Error("App", "DataChanged handler failed: " + ex.Message); }
    }

    private void SetStatus(LinkStatus s, string? detail = null)
    {
        Status = s;
        if (s == LinkStatus.Ready) Pictures.LoadChannel();
        if (s is LinkStatus.Disconnected or LinkStatus.Failed or LinkStatus.Reconnecting) Pictures.EndSession();
        StatusDetail = detail;
        try { StatusChanged?.Invoke(); } catch (Exception ex) { Log.Error("App", "StatusChanged handler failed: " + ex.Message); }
    }

    internal void SetSync(SyncProgress? p)
    {
        Sync = p;
        try { StatusChanged?.Invoke(); } catch { /* ignore */ }
    }

    internal MeshCoreSession RequireSession() =>
        Session is { IsRunning: true } s ? s : throw new MeshCoreException(MeshCoreErrorKind.NotConnected);

    internal string RequireRadioId() => Radio?.Id ?? throw new MeshCoreException(MeshCoreErrorKind.NotConnected);

    // MARK: Connection lifecycle

    private IMeshTransport CreateTransport(ConnectionTarget t) => t.Kind switch
    {
#if !XCAN_ANDROID_SHARED
        ConnectionKind.Serial => new SerialTransport(t.Address),
#endif
        ConnectionKind.Tcp => TcpTransportFactory?.Invoke(t) ?? new TcpTransport(t.Address, t.Port),
        ConnectionKind.Bluetooth => BluetoothTransportFactory?.Invoke(t) ?? throw new NotSupportedException(L.T("Bluetooth is not available on this system.")),
        ConnectionKind.Simulator => SimulatorFactory?.Invoke() ?? new SimulatedRadio(),
        _ => throw new NotSupportedException(),
    };

    /// <summary>Connects to a radio and runs the initial sync. Throws on failure.</summary>
    public Task ConnectAsync(ConnectionTarget target, CancellationToken ct = default) => ConnectPinnedAsync(target, null, ct);

    /// <summary>Reject a reused IP, serial port or Bluetooth address before importing or syncing anything.</summary>
    public Task ConnectProfileAsync(string radioId, ConnectionTarget target, CancellationToken ct = default)
    {
        if (Db.GetRadio(radioId) is null || RadioLinksFor(radioId)?.Contains(target) != true)
            throw new InvalidOperationException(L.T("This connection is no longer saved for the selected radio."));
        return ConnectPinnedAsync(target, radioId, ct);
    }

    private async Task ConnectPinnedAsync(ConnectionTarget target, string? expectedRadio, CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (expectedRadio != null && IsReady && RadioId == expectedRadio && RadioLinkRules.SameEndpoint(CurrentTarget, target)) return;
            CancelRecovery();
            _userDisconnect = false;
            await TeardownSessionAsync(LinkStatus.Disconnected, disconnectTransport: true).ConfigureAwait(false);
            await ConnectCoreAsync(target, null, ct, expectedRadio).ConfigureAwait(false);
        }
        finally { _connectLock.Release(); }
    }

    // Pairing may fail during discovery or be wrapped by the first session write.
    // A rejected prompt requires a new user action, even after a healthy link drops.
    private static bool PairingRejected(Exception error) =>
        error is BluetoothPairingException or { InnerException: BluetoothPairingException };

    private async Task ConnectCoreAsync(ConnectionTarget target, int? reconnectAttempt, CancellationToken ct,
        string? expectedRadio = null)
    {
        // Transport discovery has its own retry. Once connected, a Windows link can still
        // drop during the first contact download. Only retry a confirmed loss, once,
        // before draining messages or starting the ready tasks. Never replay a command.
        bool CanRetry(Exception ex) => RetryBluetoothStartup && target.Kind == ConnectionKind.Bluetooth &&
            reconnectAttempt is null && !_userDisconnect && !ct.IsCancellationRequested &&
            ex is MeshCoreException { Kind: MeshCoreErrorKind.ConnectionLost or MeshCoreErrorKind.NotConnected } &&
            !PairingRejected(ex);

        async Task RetryStartupAsync(string? id)
        {
            var retry = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _reconnectCts = retry;
            try
            {
                if (_userDisconnect) retry.Cancel();
                retry.Token.ThrowIfCancellationRequested();
                Log.Info("Connection", "Bluetooth dropped during setup. Reopening the saved link once.");
                await WaitForRetryAsync(retry, TimeSpan.FromSeconds(1.5),
                    L.T("Bluetooth interrupted. Trying again…")).ConfigureAwait(false);
                await ConnectCoreAsync(target, 1, retry.Token, id).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (retry.IsCancellationRequested)
            {
                SetStatus(LinkStatus.Disconnected);
                throw;
            }
            finally
            {
                Interlocked.CompareExchange(ref _reconnectCts, null, retry);
                retry.Dispose();
            }
        }

        SetStatus(reconnectAttempt is null ? LinkStatus.Connecting : LinkStatus.Reconnecting, target.Describe());
        Log.Info("Connection", $"Connecting to {target.Describe()}");
        IMeshTransport transport;
        try { transport = CreateTransport(target); }
        catch (Exception ex)
        {
            // e.g. Bluetooth isn't available: don't leave the status on "Connecting".
            Log.Warn("Connection", $"Connect failed: {ex.Message}");
            SetStatus(LinkStatus.Failed, ex.Message);
            throw;
        }
        var session = new MeshCoreSession(transport, SessionConfiguration.Default with { ClientIdentifier = "MC1W" });
        // Keep boot grace local to this session. Mark the actual outgoing command,
        // including CLI-triggered restarts, before the transport can drop.
        long rebootGraceUntil = 0;
        session.FrameTraced += (outgoing, frame) =>
        {
            if (!outgoing && ReferenceEquals(Session, session))
                Interlocked.Exchange(ref _lastInbound, Environment.TickCount64);
            else if (outgoing && frame.Length > 0 && (CommandCode)frame[0] is CommandCode.Reboot or CommandCode.FactoryReset)
                Interlocked.Exchange(ref rebootGraceUntil, Environment.TickCount64 + 30_000);
            if (!Log.DebugEnabled) return;
            // Even routine setup can include channel keys, PINs and message
            // bodies. Keep frame diagnostics useful without persisting payloads.
            var detail = frame.Length == 0 ? "empty" : $"0x{frame[0]:X2}, {frame.Length} bytes";
            Log.Debug("Frame", $"{(outgoing ? "→" : "←")} {detail}");
        };
        try
        {
            await session.StartAsync(reconnectAttempt, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (expectedRadio != null && session.SelfInfo?.PublicKey.ToHex() != expectedRadio)
                throw new RadioChangedException();
        }
        catch (Exception ex)
        {
            Log.Warn("Connection", $"Connect failed: {ex.Message}");
            if (session.IsRunning)
            {
                try { await session.StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
            try { await transport.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            if (CanRetry(ex))
            {
                await RetryStartupAsync(expectedRadio).ConfigureAwait(false);
                return;
            }
            SetStatus(ct.IsCancellationRequested ? LinkStatus.Disconnected : LinkStatus.Failed, ex.Message);
            throw;
        }

        Session = session;
        CurrentTarget = target;
        _lastSelfInfo = session.SelfInfo;
        ContactsFull = false;
        _sessionCts = new CancellationTokenSource();
        var sessionToken = _sessionCts.Token;
        session.ConnectionStateChanged += s => OnSessionStateChanged(session, s,
            unexpectedDrop: Environment.TickCount64 >= Interlocked.Read(ref rebootGraceUntil));

        SetStatus(LinkStatus.Syncing, L.T("Reading radio info…"));
        try
        {
            Capabilities = await session.QueryDeviceAsync(ct).ConfigureAwait(false);
            var self = session.SelfInfo!;
            Radio = RegisterRadio(self, Capabilities, target);
            StoreRadioInfo();
            Settings.Update(s =>
            {
                s.LastConnection = target;
                s.RecentConnections.RemoveAll(r => r.Kind == target.Kind && r.Address == target.Address && r.Port == target.Port);
                s.RecentConnections.Insert(0, target);
                if (s.RecentConnections.Count > 8) s.RecentConnections.RemoveRange(8, s.RecentConnections.Count - 8);
                RememberRadioLink(s, Radio!.Id, target);
            });
            Notify(DataKind.Radio);
            await SyncDeviceTimeAsync(session, ct).ConfigureAwait(false);
            LoadClockCheck(Radio.Id);

            // Event loop first so nothing pushed during sync is lost.
            _eventLoop = Task.Run(() => EventLoopAsync(session, sessionToken));
            await RunInitialSyncAsync(session, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await RunRadio118ReadyTasksAsync(session, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!session.IsRunning || !transport.IsConnected) throw new MeshCoreException(MeshCoreErrorKind.ConnectionLost);
            session.StartAutoMessageFetching();
            session.RequestMessageDrain();
            LastSyncRadioId = RadioId;
            LastSyncAt = DateTimeOffset.Now;
            SetSync(null);
            SetStatus(LinkStatus.Ready, target.Describe());
            Log.Info("Connection", $"Ready: {self.Name} ({Capabilities.Model} {Capabilities.Version})");
            StartBatteryPolling(session);
            Messages.ResumePendingAfterConnect();
        }
        catch (Exception ex)
        {
            var lost = !session.IsRunning || !transport.IsConnected;
            var early = Sync?.Phase is null or "Contacts" or "Channels";
            if (lost && early && CanRetry(ex))
            {
                var id = session.SelfInfo!.PublicKey.ToHex();
                await TeardownSessionAsync(LinkStatus.Connecting, true).ConfigureAwait(false);
                await RetryStartupAsync(id).ConfigureAwait(false);
                return;
            }
            if (ct.IsCancellationRequested || _userDisconnect)
            {
                await TeardownSessionAsync(LinkStatus.Disconnected, true).ConfigureAwait(false);
                throw new OperationCanceledException(ct);
            }
            Log.Error("Connection", $"Initial sync failed: {ex.Message}");
            SetSync(null);
            if (!lost)
            {
                // The link is up; keep it usable even if part of the sync failed.
                MarkSyncFailed(ex.Message);
                session.StartAutoMessageFetching();
                SetStatus(LinkStatus.Ready, L.F("Connected (sync incomplete: {0})", ex.Message));
                StartBatteryPolling(session);
            }
            else
            {
                await TeardownSessionAsync(LinkStatus.Failed, true, ex.Message).ConfigureAwait(false);
                throw;
            }
        }
    }

    private sealed class RadioChangedException() : InvalidOperationException(
        L.T("The radio identity changed. Reconnect stopped before sync."));

    private RadioRecord RegisterRadio(SelfInfo self, DeviceCapabilities caps, ConnectionTarget target)
    {
        var id = self.PublicKey.ToHex();
        var r = Db.GetRadio(id) ?? new RadioRecord { Id = id };
        r.Name = self.Name;
        r.PublicKey = self.PublicKey;
        r.Model = caps.Model;
        r.FirmwareVersion = caps.Version;
        r.FirmwareBuild = caps.FirmwareBuild;
        r.FirmwareCode = caps.FirmwareVersion;
        r.MaxContacts = caps.MaxContacts;
        r.MaxChannels = caps.MaxChannels;
        r.LastConnected = Time.Now();
        // Preserve the previous 1.8 endpoint before replacing LastConnection with a new link.
        if (target.Kind is ConnectionKind.Bluetooth or ConnectionKind.Tcp or ConnectionKind.Serial &&
            StoredLastConnection(r) is { } previous && previous.Kind != target.Kind && RadioIdFor(previous) == id)
            RememberRadioLink(Settings.Current, id, previous);
        r.LastConnection = System.Text.Json.JsonSerializer.Serialize(target);
        r.OcvPreset ??= Utilities.OcvPresets.ForManufacturer(caps.Model);
        Db.UpsertRadio(r);
        return r;
    }

    private async Task SyncDeviceTimeAsync(MeshCoreSession session, CancellationToken ct)
    {
        try
        {
            // After a confirmed restart, correct even a small lag and read it back.
            var result = await CheckClockAsync(session, automatic: !ClockRepairPending, ct).ConfigureAwait(false);
            var report = $"Radio clock (initial offset {result.InitialOffsetSeconds}s): {result.Message}";
            if (result.WriteAccepted && !result.WithinTolerance) Log.Warn("Connection", report);
            else Log.Info("Connection", report);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Warn("Connection", "Could not sync radio clock: " + ex.Message); }
    }

    private void StartBatteryPolling(MeshCoreSession session)
    {
        _batteryTimer?.Dispose();
        Interlocked.Exchange(ref _lastBattery, 0);
        _batteryTimer = new Timer(async _ =>
        {
            if (session != Session || !IsReady) return;
            if (OperatingSystem.IsAndroid() && !Messages.AppIsForeground &&
                CurrentTarget?.Kind is (ConnectionKind.Bluetooth or ConnectionKind.Tcp) && CanSkipBackgroundPoll(
                    Environment.TickCount64, Interlocked.Read(ref _lastInbound),
                    Interlocked.Read(ref _lastBattery), BatteryPercent)) return;
            await CheckLinkAsync(session).ConfigureAwait(false);
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2));
    }

    // Recent incoming packets already prove that the link is alive. Never skip
    // the first reading, a silent link, or a battery nearing the 15% alert.
    internal static bool CanSkipBackgroundPoll(long now, long inbound, long battery, int? percent) =>
        percent > 20 && battery > 0 && inbound > battery &&
        now - inbound is >= 0 and < 90_000 && now - battery < 6 * 60_000;

    // Sleep can leave a stale BLE handle or a half-open TCP stream without a disconnect event.
    // Reuse the battery query. Only two timeouts with no incoming frames justify teardown.
    public void ResumeBluetooth(bool afterSleep = false)
    {
        if (_userDisconnect) return;
        if (Status == LinkStatus.Reconnecting) RetryConnectionNow();
        else if (Session is { } s && IsReady && CurrentTarget?.Kind is ConnectionKind.Bluetooth or ConnectionKind.Tcp)
        {
            var last = Interlocked.Read(ref _lastInbound);
            // A real resume can happen without a matching advance in the uptime clock.
            if (afterSleep || Environment.TickCount64 - last >= 30_000)
                _ = VerifyAfterWakeAsync(s, last);
        }
    }

    private async Task VerifyAfterWakeAsync(MeshCoreSession session, long last)
    {
        // Give the adapter time to wake. Any frame during this grace period suffices.
        await Task.Delay(1250).ConfigureAwait(false);
        if (!_userDisconnect && Session == session && IsReady && last == Interlocked.Read(ref _lastInbound))
            await CheckLinkAsync(session).ConfigureAwait(false);
    }

    private async Task CheckLinkAsync(MeshCoreSession session)
    {
        if (Interlocked.Exchange(ref _checkingLink, 1) != 0) return;
        try
        {
            if (!IsReady || Session != session || _userDisconnect || _sessionCts is not { } life) return;
            var ct = life.Token;
            long last = Interlocked.Read(ref _lastInbound);
            if (await ReadBatteryAsync(session, ct).ConfigureAwait(false) || CurrentTarget?.Kind is not (ConnectionKind.Bluetooth or ConnectionKind.Tcp)
                || !Settings.Current.AutoReconnect || last != Interlocked.Read(ref _lastInbound)) return;
            await Task.Delay(2000, ct).ConfigureAwait(false);
            if (!IsReady || Session != session || last != Interlocked.Read(ref _lastInbound) ||
                await ReadBatteryAsync(session, ct).ConfigureAwait(false)) return;
            if (last == Interlocked.Read(ref _lastInbound) && Settings.Current.AutoReconnect && !PowerOffOwns(session))
                await RecoverLostSessionAsync(session, last).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Debug("Connection", ex.Message); }
        finally { Volatile.Write(ref _checkingLink, 0); }
    }

    public async Task RefreshBatteryAsync()
    {
        if (Session is { IsRunning: true } s) await ReadBatteryAsync(s, default).ConfigureAwait(false);
    }

    private async Task<bool> ReadBatteryAsync(MeshCoreSession s, CancellationToken ct)
    {
        try
        {
            var previous = Battery;
            var reading = await s.GetBatteryAsync(ct).ConfigureAwait(false);
            if (Session != s || ct.IsCancellationRequested) return true;
            Battery = reading;
            Interlocked.Exchange(ref _lastBattery, Environment.TickCount64);
            Notify(DataKind.Radio);
            try { StatusChanged?.Invoke(); } catch { /* ignore */ }
            var pct = BatteryPercent;
            if (Settings.Current.AllowsAlerts() && Settings.Current.NotifyLowBattery && pct is <= 15 && (previous is null || Utilities.OcvPresets.Percent(previous.Level, OcvCurve) > 15))
                Notifier.ShowInfo(L.T("Radio battery low"), L.F("{0} is at {1}%.", SelfName, pct));
        }
        catch (MeshCoreException ex) when (ex.Kind is MeshCoreErrorKind.Timeout or MeshCoreErrorKind.NotConnected or MeshCoreErrorKind.ConnectionLost)
        {
            Log.Debug("Battery", ex.Message);
            return false;
        }
        catch (Exception ex) { Log.Debug("Battery", ex.Message); }
        return true;
    }

    public int[]? OcvCurve =>
        Radio?.OcvPreset == "custom" ? Utilities.OcvPresets.ParseCustom(Radio.CustomOcv) : Utilities.OcvPresets.Find(Radio?.OcvPreset)?.Curve ?? Utilities.OcvPresets.Default.Curve;

    public int? BatteryPercent => Battery is { Level: > 0 } b ? Utilities.OcvPresets.Percent(b.Level, OcvCurve) : null;

    private void OnSessionStateChanged(MeshCoreSession session, ConnectionState state, bool unexpectedDrop = false)
    {
        // A power off that owns this link handles its loss itself (no reconnect).
        if (state.Kind != ConnectionStateKind.Disconnected || !ReferenceEquals(session, Session) || _userDisconnect || PowerOffOwns(session)) return;
        _ = Task.Run(() => RecoverLostSessionAsync(session, unexpectedDrop: unexpectedDrop));
    }

    private async Task RecoverLostSessionAsync(MeshCoreSession session, long? silentSince = null, bool unexpectedDrop = false)
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_userDisconnect || !ReferenceEquals(session, Session) || PowerOffOwns(session)) return;
            if (silentSince.HasValue && (silentSince != Interlocked.Read(ref _lastInbound) || !Settings.Current.AutoReconnect)) return;
            Log.Warn("Connection", "Radio connection lost");
            var target = CurrentTarget;
            var restart = AwaitingClockRestart(session);
            // A network lease or serial port may now point at a different companion.
            var expected = RadioId;
            var unexpected = unexpectedDrop && !restart && Status == LinkStatus.Ready && expected != null;
            await TeardownSessionAsync(LinkStatus.Disconnected, disconnectTransport: true,
                restart ? L.T("Radio restarting…") : L.T("Connection lost")).ConfigureAwait(false);
            if (target is not null && !_userDisconnect && (Settings.Current.AutoReconnect || restart))
                StartReconnectLoop(target, expected, unexpected);
        }
        finally { _connectLock.Release(); }
    }

    internal static int ReconnectDelaySeconds(ConnectionKind kind, int attempt, bool windows, bool unexpected,
        bool androidBackground = false)
    {
        if (attempt == 1 && (kind != ConnectionKind.Bluetooth || (windows && unexpected))) return 1;
        // Save repeated scans when the phone has been away from the radio for
        // minutes. Returning to XCAN wakes this delay immediately via RetryConnectionNow.
        if (androidBackground && kind == ConnectionKind.Bluetooth && attempt >= 7)
            return attempt >= 10 ? 120 : 60;
        return Math.Min(30, 1 << Math.Min(attempt, 5));
    }

    private void StartReconnectLoop(ConnectionTarget target, string? verifyRadio, bool unexpected)
    {
        // A confirmed repair includes reconnecting to verify it, even when the
        // general auto-reconnect preference is off. Never change that preference.
        var bounded = verifyRadio != null && !Settings.Current.AutoReconnect;
        CancelRecovery();
        var cts = new CancellationTokenSource();
        _reconnectCts = cts;
        if (unexpected) Pictures.ArmBorrowedSlotRecovery(verifyRadio, cts.Token);
        _ = Task.Run(async () =>
        {
            try { await ReconnectAsync().ConfigureAwait(false); }
            finally
            {
                Interlocked.CompareExchange(ref _reconnectCts, null, cts);
                cts.Dispose();
            }
        });

        async Task ReconnectAsync()
        {
            var attempt = 0;
            while (!cts.IsCancellationRequested && !_userDisconnect && (!bounded || attempt < 3))
            {
                if (cts != _reconnectCts || cts.IsCancellationRequested) return;
                attempt++;
                var delay = TimeSpan.FromSeconds(ReconnectDelaySeconds(target.Kind, attempt,
                    OperatingSystem.IsWindows(), unexpected, OperatingSystem.IsAndroid() && !Messages.AppIsForeground));
                var hint = attempt >= 3 && target.Kind == ConnectionKind.Bluetooth
                    ? L.T(" Another device may be using the radio. Check other phones or apps.") : "";
                try
                {
                    await WaitForRetryAsync(cts, delay,
                        L.F("Reconnecting (attempt {0}) in {1:0}s…", attempt, delay.TotalSeconds) + hint).ConfigureAwait(false);
                    await _connectLock.WaitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                try
                {
                    if (cts.IsCancellationRequested || _userDisconnect || Session is { IsRunning: true }) return;
                    if (!bounded && !Settings.Current.AutoReconnect)
                    {
                        SetStatus(LinkStatus.Disconnected);
                        return;
                    }
                    await ConnectCoreAsync(target, attempt, cts.Token, verifyRadio).ConfigureAwait(false);
                    Log.Info("Connection", "Reconnected");
                    return;
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
                catch (RadioChangedException) { return; }
                catch (Exception ex) when (PairingRejected(ex)) { return; } // Keep the failure and its reason visible.
                catch (Exception ex) { Log.Warn("Connection", $"Reconnect attempt {attempt} failed: {ex.Message}"); }
                finally { _connectLock.Release(); }
            }
        }
    }

    private void CancelRecovery()
    {
        // The startup retry may finish while another thread asks to disconnect.
        try { Volatile.Read(ref _reconnectCts)?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    public void CancelReconnect()
    {
        CancelRecovery();
        if (Status == LinkStatus.Reconnecting) SetStatus(LinkStatus.Disconnected);
    }

    public async Task DisconnectAsync()
    {
        _userDisconnect = true;
        CancelRecovery();
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try { await TeardownSessionAsync(LinkStatus.Disconnected, disconnectTransport: true).ConfigureAwait(false); }
        finally { _connectLock.Release(); }
    }

    private async Task TeardownSessionAsync(LinkStatus finalStatus, bool disconnectTransport, string? detail = null)
    {
        _restartingForClock = null;
        ClockReading = null;
        ClockRepairStatus = null;
        var session = Session;
        _batteryTimer?.Dispose();
        _batteryTimer = null;
        _sessionCts?.Cancel();
        lock (_deltaSyncGate) _deltaSyncCts?.Cancel();
        Remote.OnDisconnected();
        Messages.OnDisconnected();
        Tools.OnDisconnected();
        if (session is not null)
        {
            Session = null;
            try { await session.StopAsync(disconnectTransport).ConfigureAwait(false); } catch { /* ignore */ }
            try { await session.Transport.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            if (Radio is not null) Db.MarkAllSessionsDisconnected(Radio.Id);
            Notify(DataKind.Sessions);
        }
        if (_eventLoop is not null)
        {
            try { await _eventLoop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
            _eventLoop = null;
        }
        Battery = null;
        SetSync(null);
        SetStatus(finalStatus, detail);
    }

    public void FlushLastConversation()
    {
        try { Settings.FlushLastConversation(); }
        catch (Exception ex) { Log.Warn("Settings", $"Failed to save chat selection: {ex.Message}"); }
    }

    public async ValueTask DisposeAsync()
    {
        FlushLastConversation();
        await DisconnectAsync().ConfigureAwait(false);
        await Task.Run(Db.Optimize).ConfigureAwait(false);
        Db.Checkpoint();
    }

    /// <summary>Forgets a radio and all of its local data.</summary>
    public void ForgetRadio(string radioId)
    {
        var links = RadioLinksFor(radioId);
        Pictures.Forget(radioId);
        Db.DeleteRadioData(radioId);
        Settings.Update(s =>
        {
            s.RepeaterWatches?.Remove(radioId);
            s.LastForeground?.Remove(radioId);
            s.AppliedRadioPresets.Remove(radioId);
            s.PreRepeatRadio.Remove(radioId);
            s.RadioLinks.Remove(radioId);
            if (links == null) return;
            s.RecentConnections.RemoveAll(links.Contains);
            if (s.LastConnection is { } target && links.Contains(target)) s.LastConnection = null;
        });
        if (Radio?.Id == radioId && !IsConnected) Radio = null;
        Notify(DataKind.Radio);
        Notify(DataKind.Conversations);
        Notify(DataKind.Contacts);
    }

    /// <summary>Opens the last-used radio's data read-only while offline.</summary>
    public void LoadOfflineRadio()
    {
        if (Radio is not null) return;
        Radio = Db.GetRadios().FirstOrDefault();
        if (Radio is not null) Notify(DataKind.Radio);
    }

    /// <summary>Shows another known radio's data while disconnected.</summary>
    public void SetOfflineRadio(string radioId)
    {
        if (IsConnected || Db.GetRadio(radioId) is not { } r) return;
        Radio = r;
        Notify(DataKind.Radio);
        Notify(DataKind.Contacts);
        Notify(DataKind.Channels);
        Notify(DataKind.Conversations);
    }

    // MARK: Last known radio settings (so backups can be made while disconnected)

    private sealed record StoredRadioInfo(SelfInfo? Self, DeviceCapabilities? Capabilities);

    private static string RadioInfoPath(string radioId) => Path.Combine(AppPaths.Root, "radio-info", radioId + ".json");

    private void StoreRadioInfo()
    {
        try
        {
            if (Radio is null || _lastSelfInfo is null) return;
            var path = RadioInfoPath(Radio.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new StoredRadioInfo(_lastSelfInfo, Capabilities)));
        }
        catch (Exception ex) { Log.Debug("App", "Couldn't store radio info: " + ex.Message); }
    }

    /// <summary>The radio's settings from this session, or as they were the last time it was connected.</summary>
    public (SelfInfo? Self, DeviceCapabilities? Capabilities) GetRadioInfo(string radioId)
    {
        if (Radio?.Id == radioId && _lastSelfInfo is not null) return (_lastSelfInfo, Capabilities);
        try
        {
            var path = RadioInfoPath(radioId);
            if (File.Exists(path) && System.Text.Json.JsonSerializer.Deserialize<StoredRadioInfo>(File.ReadAllText(path)) is { } info)
                return (info.Self, info.Capabilities);
        }
        catch (Exception ex) { Log.Debug("App", "Couldn't read radio info: " + ex.Message); }
        return (null, null);
    }

    public void UpdateRadioRecord(Action<RadioRecord> change)
    {
        if (Radio is null) return;
        change(Radio);
        Db.UpsertRadio(Radio);
        Notify(DataKind.Radio);
    }

    internal void RefreshSelfInfo(SelfInfo info)
    {
        _lastSelfInfo = info;
        StoreRadioInfo();
        if (Radio is not null && Radio.Name != info.Name) { Radio.Name = info.Name; Db.UpsertRadio(Radio); }
        Notify(DataKind.Radio);
        try { StatusChanged?.Invoke(); } catch { /* ignore */ }
    }
}
