using System.Threading.Channels;
using Android.Bluetooth;
using MC1.Core.Services;
using MeshCore;
using UUID = Java.Util.UUID;

namespace Xcan.Mobile.Bluetooth;

/// <summary>MeshCore uses one Nordic UART notification per frame, with no serial framing.</summary>
internal sealed class AndroidBleTransport(AndroidBluetooth bluetooth, ConnectionTarget target) : IMeshTransport
{
    private static readonly UUID Rx = UUID.FromString("6e400002-b5a3-f393-e0a9-e50e24dcca9e")!;
    private static readonly UUID Tx = UUID.FromString("6e400003-b5a3-f393-e0a9-e50e24dcca9e")!;
    private static readonly UUID Cccd = UUID.FromString("00002902-0000-1000-8000-00805f9b34fb")!;
    private const string Disconnected = "Bluetooth disconnected. Move closer to the radio and try Reconnect.";
    private const string WrongService = "Select a MeshCore companion running Bluetooth firmware.";

    private readonly SemaphoreSlim _writes = new(1, 1);
    private Link? _current;
    public string Description => target.DisplayName ?? "MeshCore";
    public bool IsConnected => Volatile.Read(ref _current)?.Ready == true;
    public bool SupportsPipelinedReads => false;
    public ChannelReader<byte[]> Received => Volatile.Read(ref _current)?.Frames.Reader
        ?? throw new TransportException(Disconnected);

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (IsConnected) return;
        // One callback, GATT client and reader per attempt. A late notification or disconnect
        // from the previous connection cannot affect a newly reconnected radio.
        var link = new Link();
        Interlocked.Exchange(ref _current, link)?.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, link.Closed);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var gatt = await bluetooth.ConnectAsync(target.Address, link, timeout.Token).ConfigureAwait(false);
            await link.OpenAsync(gatt, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TransportException(link.Closed.IsCancellationRequested ? link.CloseReason :
                "Bluetooth timed out. Check for a pairing prompt and disconnect other radio apps.");
        }
        catch (Java.Lang.SecurityException) { throw new TransportException(AndroidBluetooth.PermissionError); }
        catch (Java.Lang.RuntimeException) { throw new TransportException(Disconnected); }
        finally
        {
            if (!link.Ready) link.Close();
        }
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        var link = Volatile.Read(ref _current);
        if (link?.Ready != true) throw new TransportException(Disconnected);
        // Without a response, Android can silently truncate an oversized ATT
        // write. MeshCore frames cannot be split across UART characteristics.
        if (payload.Length > link.MaxWriteSize)
            throw new TransportException($"This radio accepts up to {link.MaxWriteSize} bytes per Bluetooth frame.");
        await _writes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, link.Closed);
            // Some radios protect the first command, others protect the subscription.
            // Leave time for the system PIN prompt in either case.
            timeout.CancelAfter(TimeSpan.FromSeconds(link.HasWritten ? 12 : 60));
            try { await link.WriteAsync(payload, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TransportException(link.Closed.IsCancellationRequested ? link.CloseReason :
                    "The radio did not confirm the Bluetooth write. Reconnect before retrying.");
            }
            catch (Java.Lang.SecurityException) { throw new TransportException(AndroidBluetooth.PermissionError); }
            catch (Java.Lang.RuntimeException) { throw new TransportException(Disconnected); }
        }
        catch
        {
            // A cancelled write can still complete on Android. Retire this client before
            // allowing another send so a late callback can never confirm the wrong frame.
            link.Close();
            throw;
        }
        finally { _writes.Release(); }
    }

    public Task DisconnectAsync()
    {
        Volatile.Read(ref _current)?.Close();
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());

    private sealed class Link : BluetoothGattCallback
    {
        private static TaskCompletionSource<GattStatus> Completion() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly CancellationTokenSource _closed = new();
        private readonly TaskCompletionSource<GattStatus> _connected = Completion();
        private readonly TaskCompletionSource<GattStatus> _services = Completion();
        private readonly TaskCompletionSource<GattStatus> _mtu = Completion();
        private readonly TaskCompletionSource<GattStatus> _subscribed = Completion();
        private TaskCompletionSource<GattStatus>? _ack;
        private BluetoothGatt? _gatt;
        private BluetoothGattCharacteristic? _rx;
        private GattWriteType _writeType;
        private volatile int _attPayload = 20;
        private volatile bool _ready;

        public readonly Channel<byte[]> Frames = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(1024) { SingleReader = true });
        public CancellationToken Closed => _closed.Token;
        public string CloseReason { get; private set; } = Disconnected;
        public bool Ready => _ready && !Closed.IsCancellationRequested;
        public bool HasWritten { get; private set; }
        public int MaxWriteSize => _writeType == GattWriteType.NoResponse ? _attPayload : int.MaxValue;

        public async Task OpenAsync(BluetoothGatt gatt, CancellationToken ct)
        {
            // The first connection callback may arrive before ConnectGatt returns.
            Volatile.Write(ref _gatt, gatt);
            ct.ThrowIfCancellationRequested();
            Check(await _connected.Task.WaitAsync(ct).ConfigureAwait(false));
            if (!gatt.DiscoverServices()) throw new TransportException("Bluetooth service discovery failed.");
            Check(await _services.Task.WaitAsync(ct).ConfigureAwait(false));
            var service = gatt.GetService(AndroidBluetooth.Service) ?? throw new TransportException(WrongService);
            _rx = service.GetCharacteristic(Rx) ?? throw new TransportException(WrongService);
            _writeType = (_rx.Properties & GattProperty.Write) != 0 ? GattWriteType.Default :
                (_rx.Properties & GattProperty.WriteNoResponse) != 0 ? GattWriteType.NoResponse :
                throw new TransportException(WrongService);
            var tx = service.GetCharacteristic(Tx) ?? throw new TransportException(WrongService);
            var descriptor = tx.GetDescriptor(Cccd) ?? throw new TransportException(WrongService);

            // The default ATT payload is only 20 bytes. Serialize MTU negotiation, the
            // notification subscription and all subsequent commands on Android's GATT queue.
            if (!gatt.RequestMtu(247)) throw new TransportException("Bluetooth could not request larger packets.");
            Check(await _mtu.Task.WaitAsync(ct).ConfigureAwait(false));
            if (!gatt.SetCharacteristicNotification(tx, true)) throw new TransportException(WrongService);
            byte[] value = (tx.Properties & GattProperty.Notify) != 0 ? [1, 0] :
                (tx.Properties & GattProperty.Indicate) != 0 ? [2, 0] : throw new TransportException(WrongService);
            // Android handles the PIN prompt when the radio requires authenticated access.
            bool started = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? gatt.WriteDescriptor(descriptor, value) == 0
                : descriptor.SetValue(value) && gatt.WriteDescriptor(descriptor);
            if (!started) throw new TransportException("Could not enable Bluetooth notifications.");
            Check(await _subscribed.Task.WaitAsync(ct).ConfigureAwait(false), gatt);
            ct.ThrowIfCancellationRequested();
            _ready = true;
        }

        public async Task WriteAsync(byte[] payload, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var gatt = Volatile.Read(ref _gatt) ?? throw new TransportException(Disconnected);
            var rx = _rx ?? throw new TransportException(Disconnected);
            var ack = Completion();
            Volatile.Write(ref _ack, ack);
            bool started;
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                started = gatt.WriteCharacteristic(rx, payload, (int)_writeType) == 0;
            else
            {
                rx.WriteType = _writeType;
                started = rx.SetValue(payload) && gatt.WriteCharacteristic(rx);
            }
            if (!started) throw new TransportException("Could not send the Bluetooth frame.");
            Check(await ack.Task.WaitAsync(ct).ConfigureAwait(false), gatt);
            HasWritten = true;
        }

        private static void Check(GattStatus status, BluetoothGatt? attributeLink = null)
        {
            if (status == GattStatus.Success) return;
            // Only an ATT response to the subscription or write can reject that operation.
            // The same numeric values in connection callbacks can mean a link timeout.
            if (attributeLink != null && status is GattStatus.InsufficientAuthentication or
                GattStatus.InsufficientAuthorization or GattStatus.InsufficientEncryption)
            {
                if (attributeLink.Device?.BondState == Bond.Bonding)
                    throw new TransportException("Finish the Android pairing prompt, then reconnect.");
                throw new BluetoothPairingException("Pair the radio in Android Bluetooth settings, then reconnect.");
            }
            throw new TransportException($"The radio refused Bluetooth access ({status}). Try reconnecting.");
        }

        public override void OnConnectionStateChange(BluetoothGatt? gatt, GattStatus status, ProfileState newState)
        {
            if (status != GattStatus.Success || newState == ProfileState.Disconnected) Close();
            else if (newState == ProfileState.Connected) _connected.TrySetResult(status);
        }

        public override void OnServicesDiscovered(BluetoothGatt? gatt, GattStatus status) =>
            _services.TrySetResult(status);

        public override void OnServiceChanged(BluetoothGatt? gatt)
        {
            // The handles can also go stale between discovery and subscription,
            // while the link is waiting for the Android pairing prompt.
            if (!_services.Task.IsCompletedSuccessfully) return;
            CloseReason = "The Bluetooth services changed. Reconnect to discover the radio again.";
            Close();
        }

        public override void OnMtuChanged(BluetoothGatt? gatt, int mtu, GattStatus status)
        {
            // Use the actual negotiated size, not the size requested above.
            // An ATT Write Command uses one byte for the opcode and two for the handle.
            if (status == GattStatus.Success) _attPayload = Math.Max(0, mtu - 3);
            _mtu.TrySetResult(status);
        }

        public override void OnDescriptorWrite(BluetoothGatt? gatt, BluetoothGattDescriptor? descriptor, GattStatus status)
        {
            if (Cccd.Equals(descriptor?.Uuid)) _subscribed.TrySetResult(status);
        }

        public override void OnCharacteristicWrite(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, GattStatus status)
        {
            if (Rx.Equals(characteristic?.Uuid)) Interlocked.Exchange(ref _ack, null)?.TrySetResult(status);
        }

        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic, byte[]? value) =>
            Notify(characteristic, value);

        public override void OnCharacteristicChanged(BluetoothGatt? gatt, BluetoothGattCharacteristic? characteristic)
        {
            // Android 13 and later deliver the frame in the byte[] overload. Never
            // read back a mutable cached value there or enqueue a duplicate callback.
            if (!OperatingSystem.IsAndroidVersionAtLeast(33))
                Notify(characteristic, characteristic?.GetValue());
        }

        private void Notify(BluetoothGattCharacteristic? characteristic, byte[]? data)
        {
            if (Closed.IsCancellationRequested || !Tx.Equals(characteristic?.Uuid) || data is not { Length: > 0 }) return;
            // Never drop a sync response silently. A full queue forces a clean resync.
            if (!Frames.Writer.TryWrite(data)) Close();
        }

        public void Close()
        {
            _closed.Cancel();
            Frames.Writer.TryComplete();
            var gatt = Interlocked.Exchange(ref _gatt, null);
            if (gatt is null) return;
            try { gatt.Disconnect(); } catch (Java.Lang.RuntimeException) { }
            try { gatt.Close(); } catch (Java.Lang.RuntimeException) { }
        }
    }
}
