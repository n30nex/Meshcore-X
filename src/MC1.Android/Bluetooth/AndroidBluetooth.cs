using Android.Bluetooth;
using Android.Bluetooth.LE;
using Android.Content;
using Android.Locations;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MeshCore;
using UUID = Java.Util.UUID;

namespace Xcan.Mobile.Bluetooth;

/// <summary>MeshCore Nordic UART discovery. Android owns bond storage and PIN entry.</summary>
public sealed class AndroidBluetooth(Context context, Func<Task<bool>> requestPermissions) : IBluetoothScanner
{
    internal static readonly UUID Service = UUID.FromString("6e400001-b5a3-f393-e0a9-e50e24dcca9e")!;
    internal static string PermissionError => OperatingSystem.IsAndroidVersionAtLeast(31)
        ? "Allow Nearby devices in Android app settings, then try again."
        : "Allow Location in Android app settings to scan for Bluetooth radios.";

    public static void Initialize(MeshApp core, Context context, Func<Task<bool>> requestPermissions)
    {
        // The feature flag is independent of power and runtime permissions.
        // Without BLE, the shared connection screen starts on TCP.
        if (context.PackageManager?.HasSystemFeature(Android.Content.PM.PackageManager.FeatureBluetoothLe) == false)
        {
            AppHost.Bluetooth = null;
            core.BluetoothTransportFactory = null;
            return;
        }

        var scanner = new AndroidBluetooth(context.ApplicationContext ?? context, requestPermissions);
        AppHost.Bluetooth = scanner;
        core.BluetoothTransportFactory = target => new AndroidBleTransport(scanner, target);
    }

    private BluetoothAdapter Adapter =>
        (context.GetSystemService(Context.BluetoothService!) as BluetoothManager)?.Adapter
        ?? throw new TransportException("Bluetooth LE is unavailable on this device.");

    public async Task<string?> CheckAvailabilityAsync()
    {
        try
        {
            if (!await requestPermissions().ConfigureAwait(false)) return PermissionError;
            if (!Adapter.IsEnabled) return "Turn on Bluetooth in Android settings, then try again.";
            if (!OperatingSystem.IsAndroidVersionAtLeast(31) &&
                context.GetSystemService(Context.LocationService!) is LocationManager location &&
                !(OperatingSystem.IsAndroidVersionAtLeast(28) ? location.IsLocationEnabled :
                    location.IsProviderEnabled(LocationManager.GpsProvider) || location.IsProviderEnabled(LocationManager.NetworkProvider)))
                return "Android 11 and earlier require Location to be on for Bluetooth scanning.";
            return null;
        }
        catch (TransportException ex) { return ex.Message; }
        catch (Java.Lang.SecurityException) { return PermissionError; }
    }

    internal async Task<BluetoothGatt> ConnectAsync(string address, BluetoothGattCallback callback, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await requestPermissions().WaitAsync(ct).ConfigureAwait(false))
            throw new TransportException(PermissionError);
        ct.ThrowIfCancellationRequested();
        if (!BluetoothAdapter.CheckBluetoothAddress(address))
            throw new TransportException("Scan again to select this radio.");
        var adapter = Adapter;
        if (!adapter.IsEnabled) throw new TransportException("Turn on Bluetooth in Android settings, then try again.");
        return adapter.GetRemoteDevice(address)?.ConnectGatt(context, false, callback, BluetoothTransports.Le)
            ?? throw new TransportException("Could not start a Bluetooth connection.");
    }

    // Looking up bonded devices and registering a scanner can block on the
    // Bluetooth process. The view model already marshals results to the UI.
    public Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct) =>
        Task.Run(() => ScanCoreAsync(onFound, ct), ct);

    private async Task ScanCoreAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var adapter = Adapter;
            if (adapter.BondedDevices is { } paired)
            {
                foreach (var device in paired)
                {
                    ct.ThrowIfCancellationRequested();
                    if (device.Name is { } name && IsRadio(name) && device.Address is { } address)
                        onFound(new BleDeviceInfo(address, name, null, true));
                }
            }
            var scanner = adapter.BluetoothLeScanner ?? throw new TransportException("Turn on Bluetooth and try again.");
            var callbacks = new ScanResults(onFound, ct);
            ct.ThrowIfCancellationRequested();
            scanner.StartScan(callbacks);
            try { await callbacks.Finished.Task.WaitAsync(ct).ConfigureAwait(false); }
            finally
            {
                callbacks.Stop();
                try { scanner.StopScan(callbacks); }
                catch (Java.Lang.IllegalStateException) { /* Bluetooth switched off. */ }
                catch (Java.Lang.SecurityException) { /* Permission revoked. */ }
            }
        }
        catch (Java.Lang.SecurityException) { throw new TransportException(PermissionError); }
        catch (Java.Lang.IllegalStateException) { throw new TransportException("Check that Bluetooth is on and scan again."); }
    }

    private static bool IsRadio(string name) => name.Contains("MeshCore", StringComparison.OrdinalIgnoreCase);

    private sealed class ScanResults(Action<BleDeviceInfo> onFound, CancellationToken ct) : ScanCallback
    {
        // One cache per scan. Only throttle radios already identified, since
        // a later scan response can contain a missing name or service UUID.
        private readonly Dictionary<string, (long At, string Name)> _lastReported = new(StringComparer.Ordinal);
        public readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Stop() => Finished.TrySetResult();

        public override void OnScanFailed(ScanFailure errorCode) =>
            Finished.TrySetException(new TransportException($"Could not scan for radios ({errorCode}). Wait a moment and retry."));

        public override void OnScanResult(ScanCallbackType callbackType, ScanResult? result)
        {
            if (ct.IsCancellationRequested || Finished.Task.IsCompleted || result?.Device is not { } device) return;
            try
            {
                if (device.Address is not { } address) return;
                var now = Environment.TickCount64;
                var record = result.ScanRecord;
                var name = record?.DeviceName;
                var known = _lastReported.TryGetValue(address, out var previous);
                if (string.IsNullOrWhiteSpace(name)) name = known ? previous.Name : device.Name;
                if (!known && (name is null || !IsRadio(name)) && record?.ServiceUuids?.Any(id => Service.Equals(id.Uuid)) != true) return;
                // The service UUID can arrive before the named scan response.
                // Throttle only repeated readings, never the first usable name.
                var label = string.IsNullOrWhiteSpace(name) ? "MeshCore" : name;
                if (known && previous.Name == label && now - previous.At < 1000) return;
                _lastReported[address] = (now, label);
                onFound(new BleDeviceInfo(address, label, result.Rssi, device.BondState == Bond.Bonded));
            }
            catch (Java.Lang.SecurityException) { Finished.TrySetException(new TransportException(PermissionError)); }
            catch (Java.Lang.IllegalStateException) { Finished.TrySetException(new TransportException("Check that Bluetooth is on and scan again.")); }
        }
    }
}
