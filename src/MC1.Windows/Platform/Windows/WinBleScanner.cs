using MC1.Windows.Services;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace MC1.Windows.Platform.Windows;

/// <summary>Finds MeshCore radios: already-paired LE devices plus live advertisements carrying the Nordic UART service.</summary>
public sealed class WinBleScanner : IBluetoothScanner, IBluetoothPairingRepair
{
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
        // Paired devices (they may not advertise while bonded to us).
        try
        {
            var paired = await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                Array.Empty<string>(), DeviceInformationKind.AssociationEndpoint).AsTask(ct);
            foreach (var di in paired)
            {
                if (ct.IsCancellationRequested) break;
                if (!LooksLikeMeshCore(di.Name)) continue;
                try
                {
                    using var dev = await BluetoothLEDevice.FromIdAsync(di.Id);
                    if (dev is not null && !ct.IsCancellationRequested)
                        onFound(new BleDeviceInfo(dev.BluetoothAddress.ToString("X12"), di.Name, null, true));
                }
                catch { /* stale pairing */ }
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
            if (hasService || LooksLikeMeshCore(name))
                onFound(new BleDeviceInfo(a.BluetoothAddress.ToString("X12"), name ?? "", a.RawSignalStrengthInDBm, false));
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
            // Connect cancels the scan and immediately opens the radio. Request Stop
            // during cancellation instead of waiting for a later UI continuation.
            using var cancel = ct.Register(() =>
            {
                try
                {
                    if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
                    stopped.TrySetResult();
                }
                catch (Exception ex) { stopped.TrySetException(ex); }
            });
            await stopped.Task;
        }
        finally
        {
            watcher.Received -= Received;
            watcher.Stopped -= Stopped;
        }
    }
}
