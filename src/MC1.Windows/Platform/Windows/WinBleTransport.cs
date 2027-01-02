using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Channels;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.Services;
using MeshCore;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace MC1.Windows.Platform.Windows;

/// <summary>MeshCore companion link over Bluetooth LE (Nordic UART service) using WinRT.</summary>
public sealed class WinBleTransport(ulong address, string? name, Func<string?> pinProvider, AppLog log,
    BluetoothAddressType? addressType = null) : IMeshTransport
{
    public static readonly Guid ServiceUuid = Guid.Parse("6E400001-B5A3-F393-E0A9-E50E24DCCA9E");
    public static readonly Guid WriteUuid = Guid.Parse("6E400002-B5A3-F393-E0A9-E50E24DCCA9E");
    public static readonly Guid NotifyUuid = Guid.Parse("6E400003-B5A3-F393-E0A9-E50E24DCCA9E");

    private static int _nextAttempt;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private volatile BluetoothNotificationLink _link = new();
    private BluetoothLEDevice? _device;
    private GattSession? _session;
    private GattSession? _discoverySession;
    private GattDeviceService? _service;
    private GattCharacteristic? _write;
    private GattCharacteristic? _notify;
    private bool _writeWithoutResponse;
    private bool _hasWritten;
    private TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs>? _onValue;
    private TypedEventHandler<BluetoothLEDevice, object>? _onStatus;
    private TypedEventHandler<GattSession, GattSessionStatusChangedEventArgs>? _onSessionStatus;

    public string Description => name ?? address.ToString("X12");
    public bool IsConnected => _link.IsActive;
    public bool SupportsPipelinedReads => _writeWithoutResponse;
    public ChannelReader<byte[]> Received => _link.Frames.Reader;

    public static ulong ParseAddress(string text)
    {
        var hex = text.Replace(":", "").Replace("-", "").Trim();
        return Convert.ToUInt64(hex, 16);
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        int drops = 0;
        string stage = "Device lookup";
        try
        {
            await BluetoothConnectRetry.RunAsync(
                (attempt, token) => OpenAsync(attempt,
                    () => Interlocked.Increment(ref drops), value => stage = value, token), CleanupAsync,
                (attempt, error) => log.Warn("BLE", $"{stage} failed ({BluetoothFailure.Diagnostic(error.InnerException ?? error)}). Retrying {attempt}/3."), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            log.Warn("BLE", $"{stage} failed ({BluetoothFailure.Diagnostic(ex.InnerException ?? ex)}).");
            if (ex is BluetoothUnavailableException { PairedLinkDropped: false } && Volatile.Read(ref drops) > 0)
                throw new BluetoothUnavailableException(ex.Message, pairedLinkDropped: true, inner: ex);
            throw;
        }
    }

    private async Task<BluetoothLEDevice> OpenDeviceAsync(CancellationToken ct) =>
        await WinBleEndpoint.OpenAsync(address, addressType, ct).ConfigureAwait(false)
            ?? throw new BluetoothUnavailableException(L.T("The radio wasn't found. Make sure it's switched on and in range."));

    private async Task OpenAsync(int attempt,
        Action noteDrop, Action<string> stage, CancellationToken ct)
    {
        stage("Device lookup");
        _device = await OpenDeviceAsync(ct).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextAttempt);
        var paired = _device.DeviceInformation.Pairing.IsPaired;
        var initialDevice = _device;
        var (planned, sessionFirst) = await BluetoothConnectRetry.PlanAsync(attempt, paired,
            () => initialDevice.ConnectionStatus == BluetoothConnectionStatus.Disconnected,
            token => CheckAdvertisementAsync(id, initialDevice.BluetoothAddressType, token), ct).ConfigureAwait(false);
        log.Info("BLE", $"Opening radio, link={id}, paired={paired}, address type={_device.BluetoothAddressType}, attempt={attempt}/3, planned={planned}, session first={sessionFirst}");
        if (!paired)
        {
            stage("Pairing");
            await PairAsync(ct).ConfigureAwait(false);
            // Windows may invalidate the original handle when the bond changes.
            stage("Paired device lookup");
            var original = _device;
            _device = await OpenDeviceAsync(ct).ConfigureAwait(false);
            if (!ReferenceEquals(original, _device))
                try { original.Dispose(); } catch (ObjectDisposedException) { }
        }

        // A link can come up and drop again between two status polls, even before discovery.
        stage("Link setup");
        var link = _link = new BluetoothNotificationLink();
        var device = _device;
        var bonded = paired || device.DeviceInformation.Pairing.IsPaired;
        GattSession? monitored = null;
        GattCharacteristic? subscription = null;
        int setupDrops = 0;
        int linked = device.ConnectionStatus == BluetoothConnectionStatus.Connected ? 1 : 0;
        _onStatus = (_, _) =>
        {
            try
            {
                if (!ReferenceEquals(link, _link)) return;
                if (device.ConnectionStatus == BluetoothConnectionStatus.Connected)
                {
                    Interlocked.Exchange(ref linked, 1);
                    return;
                }
                if (bonded && Interlocked.Exchange(ref linked, 0) == 1)
                {
                    Interlocked.Increment(ref setupDrops);
                    noteDrop();
                }
                // Maintenance requests automatic connections. SessionStatus tracks the live link.
                // Capture only this attempt's handles. Setup drops must invalidate it.
                if (link.IsActive && monitored is { } session && subscription is { } notify)
                {
                    _ = VerifySubscriptionAsync(id, link, device, session, notify);
                    return;
                }
                DropLink(link, $"device disconnected (link={id}, bonded={bonded}, monitored={monitored != null}, notify={subscription != null})");
            }
            catch (Exception ex)
            {
                DropLink(link, $"device status unavailable (link={id}, {BluetoothFailure.Diagnostic(ex)})");
            }
        };
        _device.ConnectionStatusChanged += _onStatus;
        var stable = false;
        Func<Task<bool>>? confirmLateLink = null;
        if (sessionFirst)
        {
            stage("Session setup");
            var maintained = await StartSessionAsync(ct).ConfigureAwait(false);
            if (bonded && maintained is not null)
            {
                Task<(bool Stable, int Drops, bool Idle)> WaitForLink(BluetoothLinkWait mode) =>
                    BluetoothLinkCheck.WaitAsync(() => (
                        device.ConnectionStatus == BluetoothConnectionStatus.Connected,
                        maintained.SessionStatus == GattSessionStatus.Active),
                        ct, observedDrops: () => Volatile.Read(ref setupDrops), mode: mode);

                var check = await WaitForLink(attempt == 1 ? BluetoothLinkWait.First : BluetoothLinkWait.Full)
                    .ConfigureAwait(false);
                stable = check.Stable;
                log.Info("BLE", $"Session stable={stable}, drops={check.Drops}, idle={check.Idle}");
                if (!stable && (check.Drops > 0 || Volatile.Read(ref setupDrops) > 0))
                    throw new BluetoothUnavailableException(L.T("Bluetooth disconnected. Close other radio apps, move closer and try Reconnect."), pairedLinkDropped: true);
                if (check.Idle)
                {
                    // A live lookup can initiate a connection but return Unreachable
                    // before the same maintained session finishes coming online.
                    confirmLateLink = async () =>
                    {
                        var late = await WaitForLink(BluetoothLinkWait.AfterUnreachable).ConfigureAwait(false);
                        log.Info("BLE", $"Late link={id}, steady={late.Stable}, drops={late.Drops}");
                        return late.Stable;
                    };
                }
            }
        }
        var discovery = BluetoothConnectRetry.ForLink(planned, stable);
        log.Info("BLE", $"Discovery link={id}, mode={discovery}, steady={stable}, observed drops={Volatile.Read(ref setupDrops)}");
        ct.ThrowIfCancellationRequested();
        stage("Service discovery");
        var discoveryStart = Environment.TickCount64;
        var phase = "service";
        try
        {
            _service = await FindServiceAsync(discovery, confirmLateLink, ct).ConfigureAwait(false);
            phase = "UART characteristics";
            stage("Characteristic discovery");
            (_write, _notify) = await FindCharacteristicsAsync(_service, discovery, ct).ConfigureAwait(false);
            phase = "complete";
        }
        finally
        {
            log.Info("BLE", $"Discovery result link={id}, phase={phase}, elapsed={Environment.TickCount64 - discoveryStart} ms, connected={Volatile.Read(ref linked) != 0}, drops={Volatile.Read(ref setupDrops)}");
        }
        _writeWithoutResponse = _write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse);
        // WinRT can deliver an event queued before the previous subscription was removed.
        // Capture this attempt's channel so it can never feed or close the next one.
        _onValue = (_, args) =>
        {
            var data = args.CharacteristicValue.ToArray();
            if (data.Length > 0) link.Frames.Writer.TryWrite(data);
        };
        stage("Notification subscription");
        link.BeginSubscription();
        _notify.ValueChanged += _onValue;
        try
        {
            var result = await BluetoothSetup.WaitAsync(token => _notify.WriteClientCharacteristicConfigurationDescriptorWithResultAsync(
                DescriptorFor(_notify)).AsTask(token), ct).ConfigureAwait(false);
            CheckStatus("Notification subscription", result.Status, result.ProtocolError);
        }
        catch (Exception ex) when (BluetoothFailure.RetrySubscription(ex, bonded, ct))
        {
            throw new BluetoothUnavailableException(BluetoothFailure.Fallback, inner: ex);
        }
        stage("Link verification");
        ct.ThrowIfCancellationRequested();
        // Prefer the session that owns the UART. A session opened for discovery
        // may be a separate WinRT handle and can report a different lifecycle.
        GattSession? uart = null;
        try { uart = _service.Session; }
        catch (Exception ex) { log.Info("BLE", $"UART session unavailable (link={id}, {BluetoothFailure.Diagnostic(ex)})."); }
        if (uart != null && !ReferenceEquals(_session, uart))
        {
            _discoverySession = _session;
            _session = uart;
            try { if (uart.CanMaintainConnection) uart.MaintainConnection = true; }
            catch (Exception ex) { log.Info("BLE", $"Maintenance unavailable (link={id}, {BluetoothFailure.Diagnostic(ex)})."); }
        }
        if (_session is null) await StartSessionAsync(ct).ConfigureAwait(false);
        if (bonded && _session is { } observed)
        {
            _onSessionStatus = (_, args) =>
            {
                if (!ReferenceEquals(link, _link)) return;
                try
                {
                    var status = args.Status;
                    var error = args.Error;
                    if (status == GattSessionStatus.Closed)
                        DropLink(link, $"GATT session closed (link={id}, error={error})");
                    log.Info("BLE", $"GATT event link={id}, state={status}, error={error}");
                }
                catch (Exception ex)
                {
                    DropLink(link, $"GATT status unavailable (link={id}, {BluetoothFailure.Diagnostic(ex)})");
                }
            };
            observed.SessionStatusChanged += _onSessionStatus;
            monitored = observed;
            subscription = _notify;
            log.Info("BLE", $"GATT watch link={id}, service={uart != null}, state={observed.SessionStatus}, maintained={observed.CanMaintainConnection && observed.MaintainConnection}");
        }
        ct.ThrowIfCancellationRequested();
        if (!link.TryActivate(deviceConnected: device.ConnectionStatus == BluetoothConnectionStatus.Connected,
                sessionClosed: monitored?.SessionStatus == GattSessionStatus.Closed))
            throw new BluetoothUnavailableException(L.T("Bluetooth connection lost"));
        log.Info("BLE", $"Connected (write {(_writeWithoutResponse ? "without" : "with")} response, max PDU {_session?.MaxPduSize})");
    }

    private async Task<bool> CheckAdvertisementAsync(int id, BluetoothAddressType type, CancellationToken ct)
    {
        var start = Environment.TickCount64;
        try
        {
            var seen = await WinBleEndpoint.CheckReconnectAsync(address, type, ct).ConfigureAwait(false);
            log.Info("BLE", $"Saved radio check link={id}, advertising={seen}, elapsed={Environment.TickCount64 - start} ms");
            return seen;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Windows can permit a paired connection even when scanning is unavailable.
            log.Info("BLE", $"Saved radio scan unavailable (link={id}, {BluetoothFailure.Diagnostic(ex)}).");
            return false;
        }
    }

    private async Task<GattSession?> StartSessionAsync(CancellationToken ct)
    {
        try
        {
            _session = await BluetoothSetup.WaitAsync(token => GattSession.FromDeviceIdAsync(_device!.BluetoothDeviceId).AsTask(token),
                ct, s => s?.Dispose()).ConfigureAwait(false);
            if (_session is not { CanMaintainConnection: true }) return null;
            _session.MaintainConnection = true;
            return _session;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Info("BLE", $"GattSession unavailable ({BluetoothFailure.Diagnostic(ex)}).");
            return null;
        }
    }

    private async Task PairAsync(CancellationToken ct)
    {
        var info = _device!.DeviceInformation;
        if (!info.Pairing.CanPair && !info.Pairing.IsPaired)
            log.Warn("BLE", "Device reports it can't pair; trying anyway");
        var pin = pinProvider();
        var custom = pin == null ? null : info.Pairing.Custom;
        void Handler(DeviceInformationCustomPairing s, DevicePairingRequestedEventArgs a)
        {
            if (a.PairingKind == DevicePairingKinds.ProvidePin && !ct.IsCancellationRequested && pin != null) a.Accept(pin);
        }
        if (custom != null) custom.PairingRequested += Handler;
        try
        {
            const DevicePairingProtectionLevel protection = DevicePairingProtectionLevel.EncryptionAndAuthentication;
            // Screen-equipped companions can change PIN on reboot. Let Windows
            // prompt by default. Never accept a numeric comparison on behalf of a user.
            var result = await BluetoothSetup.WaitAsync(token => Dispatcher.UIThread.InvokeAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                return custom == null ? await info.Pairing.PairAsync(protection).AsTask(token)
                    : await custom.PairAsync(DevicePairingKinds.ProvidePin, protection).AsTask(token);
            }), ct, timeout: TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            log.Info("BLE", "Pairing result: " + result.Status);
            if (result.Status is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired))
                throw PairingError(result.Status switch
                {
                    DevicePairingResultStatus.AuthenticationFailure or DevicePairingResultStatus.RejectedByHandler or DevicePairingResultStatus.AuthenticationTimeout =>
                        L.T("Bluetooth authentication failed. Check the PIN shown on the radio."),
                    DevicePairingResultStatus.ConnectionRejected => L.T("The radio rejected pairing. It may already be paired with another device."),
                    _ => L.F("Bluetooth pairing failed ({0}).", result.Status),
                });
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !ex.Data.Contains(BluetoothErrors.PairingKey))
        {
            ct.ThrowIfCancellationRequested();
            log.Warn("BLE", $"Pairing unavailable ({BluetoothFailure.Diagnostic(ex)}).");
            throw PairingError(L.T("Windows could not complete Bluetooth pairing."));
        }
        finally
        {
            // Windows may retire the original object during pairing.
            try { if (custom != null) custom.PairingRequested -= Handler; }
            catch (Exception ex) when (ex is ObjectDisposedException || ex.HResult == unchecked((int)0x80000013)) { }
        }
    }

    /// <summary>A pairing failure, marked so the connect dialog adds its PIN hint whatever language the message is in.</summary>
    private static TransportException PairingError(string message)
    {
        var ex = new BluetoothPairingException(message);
        ex.Data[BluetoothErrors.PairingKey] = true;
        return ex;
    }

    private void CheckStatus(string operation, GattCommunicationStatus status, byte? protocolError)
    {
        if (status == GattCommunicationStatus.Success) return;
        log.Warn("BLE", $"{operation} failed ({status}, ATT {protocolError?.ToString() ?? "n/a"})");
        if (status == GattCommunicationStatus.Unreachable)
            throw new BluetoothUnavailableException(L.T("The radio is unreachable. Check its range and disconnect other Bluetooth clients."));
        if (status == GattCommunicationStatus.AccessDenied)
            throw new TransportException(L.T("Windows denied Bluetooth access. Check Bluetooth permissions and try again."));
        if (status == GattCommunicationStatus.ProtocolError && BluetoothFailure.RequiresAuthentication(protocolError))
            throw PairingError(L.T("The radio refused Bluetooth authentication. Check its saved connection in Windows Bluetooth settings."));
        if (status == GattCommunicationStatus.ProtocolError && BluetoothFailure.StaleAttribute(protocolError))
            throw new BluetoothUnavailableException(L.T("The Bluetooth service changed. Check the companion BLE firmware and reconnect."));
        throw new TransportException(L.F("The radio refused the connection ({0}).", status));
    }

    private static BluetoothCacheMode[] DiscoveryModes(BluetoothDiscovery discovery) => discovery switch
    {
        BluetoothDiscovery.CachedFirst => [BluetoothCacheMode.Cached, BluetoothCacheMode.Uncached],
        BluetoothDiscovery.UncachedFirst => [BluetoothCacheMode.Uncached, BluetoothCacheMode.Cached],
        BluetoothDiscovery.UncachedOnly => [BluetoothCacheMode.Uncached],
        _ => throw new ArgumentOutOfRangeException(nameof(discovery))
    };

    private static Task<GattDeviceServicesResult> LookupServiceAsync(BluetoothLEDevice device, BluetoothCacheMode mode,
        CancellationToken ct) => BluetoothSetup.WaitAsync(token => device.GetGattServicesForUuidAsync(ServiceUuid, mode).AsTask(token),
            ct, late => { foreach (var extra in late.Services) extra.Dispose(); });

    private async Task<GattDeviceService> FindServiceAsync(
        BluetoothDiscovery discovery, Func<Task<bool>>? confirmLateLink, CancellationToken ct)
    {
        foreach (var mode in DiscoveryModes(discovery))
        {
            ct.ThrowIfCancellationRequested();
            var device = _device!;
            var result = await LookupServiceAsync(device, mode, ct).ConfigureAwait(false);
            if (result.Status == GattCommunicationStatus.Unreachable && confirmLateLink is not null &&
                discovery == BluetoothDiscovery.UncachedOnly)
            {
                log.Info("BLE", "Live service lookup unreachable after idle session wait. Checking the maintained link.");
                if (await confirmLateLink().ConfigureAwait(false))
                {
                    ct.ThrowIfCancellationRequested();
                    // Only use the saved service as a locator on a confirmed late
                    // link. Both characteristics still require live discovery.
                    result = await LookupServiceAsync(device, BluetoothCacheMode.Cached, ct).ConfigureAwait(false);
                }
            }
            CheckStatus($"Service lookup ({mode})", result.Status, result.ProtocolError);
            if (result.Services.Count == 0) continue;
            for (int i = 1; i < result.Services.Count; i++) result.Services[i].Dispose();
            return result.Services[0];
        }
        // A live query with no results gets a counted retry on a fresh handle.
        if (discovery == BluetoothDiscovery.UncachedOnly)
            throw new BluetoothUnavailableException(L.T("Windows couldn’t find the MeshCore service."));
        throw new TransportException(L.T("This Bluetooth device doesn't offer the MeshCore service. Is it running companion BLE firmware?"));
    }

    private static GattClientCharacteristicConfigurationDescriptorValue DescriptorFor(GattCharacteristic notify) =>
        notify.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify)
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : GattClientCharacteristicConfigurationDescriptorValue.Indicate;

    private async Task<(GattCharacteristic Write, GattCharacteristic Notify)> FindCharacteristicsAsync(
        GattDeviceService service, BluetoothDiscovery discovery, CancellationToken ct)
    {
        foreach (var mode in DiscoveryModes(discovery))
        {
            ct.ThrowIfCancellationRequested();
            // Resolve the pair from one snapshot, never from different GATT cache generations.
            var r = await BluetoothSetup.WaitAsync(token => service.GetCharacteristicsAsync(mode).AsTask(token), ct).ConfigureAwait(false);
            CheckStatus($"Characteristic lookup ({mode})", r.Status, r.ProtocolError);
            var write = r.Characteristics.FirstOrDefault(c => c.Uuid == WriteUuid &&
                (c.CharacteristicProperties & (GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse)) != 0);
            var notify = r.Characteristics.FirstOrDefault(c => c.Uuid == NotifyUuid &&
                (c.CharacteristicProperties & (GattCharacteristicProperties.Notify | GattCharacteristicProperties.Indicate)) != 0);
            if (write != null && notify != null) return (write, notify);
        }
        if (discovery == BluetoothDiscovery.UncachedOnly)
            throw new BluetoothUnavailableException(L.T("Windows couldn’t find the radio’s Bluetooth characteristics."));
        throw new TransportException(L.T("Check that the radio runs MeshCore companion BLE firmware with UART writes and notifications."));
    }

    private async Task VerifySubscriptionAsync(int id, BluetoothNotificationLink link, BluetoothLEDevice device,
        GattSession session, GattCharacteristic notify)
    {
        var first = true;
        var reason = "GATT status unavailable";
        bool SameSession()
        {
            if (!ReferenceEquals(link, _link) || !ReferenceEquals(session, _session) ||
                !ReferenceEquals(device, _device) || !ReferenceEquals(notify, _notify))
            {
                reason = "subscription replaced";
                return false;
            }
            var state = session.SessionStatus;
            if (first)
            {
                first = false;
                log.Info("BLE", $"Device reported disconnect link={id}, GATT={state}");
            }
            if (state == GattSessionStatus.Active) return true;
            reason = "GATT session closed";
            return false;
        }
        bool Connected()
        {
            reason = "device status unavailable";
            if (device.ConnectionStatus == BluetoothConnectionStatus.Connected) return true;
            reason = "device offline";
            return false;
        }
        var result = await link.CheckDisconnectAsync(SameSession, Connected, async ct =>
        {
            // Read only. Never re-enable notifications on a potentially stale handle.
            reason = "notification subscription unreadable";
            var descriptor = await notify.ReadClientCharacteristicConfigurationDescriptorAsync().AsTask(ct).ConfigureAwait(false);
            if (descriptor.Status != GattCommunicationStatus.Success ||
                descriptor.ClientCharacteristicConfigurationDescriptor != DescriptorFor(notify))
            {
                reason = $"notifications unavailable ({descriptor.Status})";
                return false;
            }
            return true;
        }).ConfigureAwait(false);
        if (result == BluetoothStatusCheck.Confirmed)
            log.Info("BLE", $"Transient device status. Active notification subscription verified (link={id}).");
        else if (result == BluetoothStatusCheck.TimedOut)
            log.Warn("BLE", $"Link lost: notification check timed out (link={id}).");
        else if (result == BluetoothStatusCheck.Lost)
            log.Warn("BLE", $"Link lost: {reason} (link={id}).");
    }

    private void DropLink(BluetoothNotificationLink link, string reason)
    {
        if (link.Drop()) log.Warn("BLE", $"Link lost: {reason}.");
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        var link = _link;
        var ch = _write ?? throw new TransportException(L.T("Not connected"));
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // A queued command belongs only to the link on which it was started.
            if (!await link.CanWriteAsync(ct).ConfigureAwait(false) || !ReferenceEquals(link, _link))
                throw new TransportException(L.T("Not connected"));
            var mode = BluetoothFrame.Mode(ch.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write),
                _writeWithoutResponse, !_hasWritten, payload.Length, _session?.MaxPduSize ?? 23);
            if (mode == BluetoothFrameWrite.Unsupported)
                throw new TransportException(L.T("The Bluetooth link cannot fit this packet. Reconnect to negotiate a larger packet size."));
            var option = mode == BluetoothFrameWrite.Unacknowledged ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
            var result = await BluetoothWrite.WaitAsync(link,
                token => ch.WriteValueWithResultAsync(payload.AsBuffer(), option).AsTask(token), ct).ConfigureAwait(false);
            if (result.Status == GattCommunicationStatus.Unreachable) DropLink(link, "write unreachable");
            if (result.Status == GattCommunicationStatus.ProtocolError && BluetoothFailure.RequiresAuthentication(result.ProtocolError))
                throw PairingError(L.T("The radio refused Bluetooth authentication. Check its saved connection in Windows Bluetooth settings."));
            if (result.Status == GattCommunicationStatus.ProtocolError && BluetoothFailure.StaleAttribute(result.ProtocolError))
                DropLink(link, "stale UART write handle");
            if (result.Status != GattCommunicationStatus.Success)
                throw new TransportException(result.ProtocolError is { } pe
                    ? L.F("Bluetooth write failed ({0}, error {1})", result.Status, pe)
                    : L.F("Bluetooth write failed ({0})", result.Status));
            if (ReferenceEquals(link, _link)) _hasWritten = true;
        }
        catch (Exception ex) when (BluetoothFailure.RequiresAuthentication(BluetoothFailure.AttError(ex)))
        {
            ct.ThrowIfCancellationRequested();
            throw PairingError(L.T("The radio refused Bluetooth authentication. Check its saved connection in Windows Bluetooth settings."));
        }
        catch (Exception ex) when (BluetoothFailure.HandleLost(ex) || BluetoothFailure.StaleAttribute(BluetoothFailure.AttError(ex)))
        {
            DropLink(link, $"write handle lost ({BluetoothFailure.Diagnostic(ex)})");
            ct.ThrowIfCancellationRequested();
            throw new TransportException(L.T("Bluetooth connection lost"), ex);
        }
        catch (Exception ex) when (BluetoothFailure.NeedsMessage(ex))
        {
            ct.ThrowIfCancellationRequested();
            log.Warn("BLE", $"Write failed ({BluetoothFailure.Diagnostic(ex)}).");
            throw new TransportException(L.T("Bluetooth write failed. Check the radio and reconnect."), ex);
        }
        finally { _writeLock.Release(); }
    }

    public Task DisconnectAsync() => CleanupAsync();

    private Task CleanupAsync()
    {
        _link.Close();
        if (_device is not null && _onStatus is not null)
            try { _device.ConnectionStatusChanged -= _onStatus; } catch { /* handle already closed */ }
        if (_session is not null && _onSessionStatus is not null)
            try { _session.SessionStatusChanged -= _onSessionStatus; } catch { /* handle already closed */ }
        try
        {
            // Release our handler without overwriting the bonded notification state on the
            // radio or leaving a descriptor write pending when another session is opened.
            if (_notify is not null && _onValue is not null) _notify.ValueChanged -= _onValue;
        }
        catch { /* the link may already be gone */ }
        _onValue = null;
        _onStatus = null;
        _onSessionStatus = null;
        _writeWithoutResponse = false;
        _hasWritten = false;
        try { if (_session is { MaintainConnection: true }) _session.MaintainConnection = false; } catch { /* handle already closed */ }
        try { if (_discoverySession is { MaintainConnection: true }) _discoverySession.MaintainConnection = false; } catch { /* handle already closed */ }
        try { _service?.Dispose(); } catch { /* ignore */ }
        try { _session?.Dispose(); } catch { /* ignore */ }
        try { _discoverySession?.Dispose(); } catch { /* ignore */ }
        _discoverySession = null;
        try { _device?.Dispose(); } catch { /* ignore */ }
        _service = null;
        _session = null;
        _device = null;
        _write = null;
        _notify = null;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
