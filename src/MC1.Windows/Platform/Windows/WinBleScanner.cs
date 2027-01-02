using MC1.Windows.Services;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace MC1.Windows.Platform.Windows;

/// <summary>Finds MeshCore radios: already-paired LE devices plus live advertisements carrying the Nordic UART service.</summary>
public sealed class WinBleScanner : IBluetoothScanner, IBluetoothPairingRepair
{
    // NUS radios can use a random static address. The first connection needs
    // the type from this scan, while saved pairings always use the Windows ID.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, BluetoothAddressType> _seen = new();
    internal BluetoothAddressType? LastAddressType(ulong address) =>
        _seen.TryGetValue(address, out var type) ? type : null;

    Task IBluetoothPairingRepair.RemoveConfirmedPairingAsync(MC1.Core.Services.ConnectionTarget target, CancellationToken ct) =>
        WinBleEndpoint.RemoveConfirmedPairingAsync(target, ct);

    public async Task<string?> CheckAvailabilityAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter is null) return L.T("No Bluetooth adapter was found on this PC.");
            if (!adapter.IsLowEnergySupported) return L.T("This PC's Bluetooth adapter doesn't support Bluetooth Low Energy.");
            var radio = await adapter.GetRadioAsync();
            if (radio is not null && radio.State != RadioState.On)
                return L.T("Bluetooth is turned off. Turn it on in Windows Settings → Bluetooth & devices, then scan again.");
            return null;
        }
        catch (Exception ex) { return L.F("Bluetooth is unavailable: {0}", ex.Message); }
    }

    private static bool LooksLikeMeshCore(string? name) =>
        !string.IsNullOrEmpty(name) && (name.StartsWith("MeshCore", StringComparison.OrdinalIgnoreCase) || name.Contains("MeshCore", StringComparison.OrdinalIgnoreCase));

    public async Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
    {
        _seen.Clear();
        // Paired devices (they may not advertise while bonded to us).
        try
        {
            var paired = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                new[] { WinBleEndpoint.AddressProperty }, DeviceInformationKind.AssociationEndpoint).AsTask(ct).WaitAsync(ct);
            foreach (var di in paired)
            {
                if (ct.IsCancellationRequested) break;
                if (!LooksLikeMeshCore(di.Name)) continue;
                if (di.Properties.TryGetValue(WinBleEndpoint.AddressProperty, out var raw) && raw is string address &&
                    ulong.TryParse(address.Replace(":", "").Replace("-", ""), System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var value))
                    onFound(new BleDeviceInfo(value.ToString("X12"), di.Name, null, true));
            }
        }
        catch { /* enumeration unavailable */ }

        ct.ThrowIfCancellationRequested();
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Received(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementReceivedEventArgs a)
        {
            if (ct.IsCancellationRequested) return;
            var name = a.Advertisement.LocalName;
            var hasService = a.Advertisement.ServiceUuids.Contains(WinBleTransport.ServiceUuid);
            if (hasService || LooksLikeMeshCore(name) || _seen.ContainsKey(a.BluetoothAddress))
            {
                if (a.BluetoothAddressType is BluetoothAddressType.Public or BluetoothAddressType.Random)
                    _seen[a.BluetoothAddress] = a.BluetoothAddressType;
                onFound(new BleDeviceInfo(a.BluetoothAddress.ToString("X12"), name ?? "", a.RawSignalStrengthInDBm, false));
            }
        }
        void Stopped(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementWatcherStoppedEventArgs e)
        {
            if (e.Error != BluetoothError.Success) stopped.TrySetException(new InvalidOperationException(L.F("Bluetooth scan stopped: {0}", e.Error)));
            else stopped.TrySetResult();
        }
        watcher.Received += Received;
        watcher.Stopped += Stopped;
        try
        {
            watcher.Start();
            await stopped.Task.WaitAsync(ct);
        }
        finally
        {
            watcher.Received -= Received;
            try
            {
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
                // Stop only requests shutdown. Do not hand the adapter to GATT
                // until Stopped arrives, or the driver misses its deadline.
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Stopping)
                    await stopped.Task.WaitAsync(TimeSpan.FromMilliseconds(1000));
            }
            catch (TimeoutException) { /* Driver omitted Stopped. */ }
            finally { watcher.Stopped -= Stopped; }
        }
    }
}
