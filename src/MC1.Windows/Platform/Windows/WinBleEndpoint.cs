using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.ViewModels;
using MeshCore;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;

namespace MC1.Windows.Platform.Windows;

internal static class WinBleEndpoint
{
    private const string AddressProperty = "System.Devices.Aep.DeviceAddress";

    // A paired LE endpoint is an AssociationEndpoint, not a device interface. In particular
    // the endpoint ID preserves the adapter and public/random address type chosen by Windows.
    private static async Task<DeviceInformation?> ResolveAsync(ulong address, CancellationToken ct)
    {
        var devices = await DeviceInformation.FindAllAsync(
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), new[] { AddressProperty },
            DeviceInformationKind.AssociationEndpoint).AsTask(ct).ConfigureAwait(false);
        return devices.SingleOrDefault(d => d.Pairing.IsPaired &&
            d.Properties.TryGetValue(AddressProperty, out var raw) && raw is string s &&
            string.Equals(s.Replace(":", "").Replace("-", ""), address.ToString("X12"), StringComparison.OrdinalIgnoreCase));
    }

    private static Task<BluetoothLEDevice> FromIdAsync(string id, CancellationToken ct) =>
        Dispatcher.UIThread.InvokeAsync(async () => await BluetoothLEDevice.FromIdAsync(id).AsTask(ct));

    internal static async Task<BluetoothLEDevice?> OpenAsync(ulong address, CancellationToken ct)
    {
        var endpoint = await ResolveAsync(address, ct).ConfigureAwait(false);
        var device = endpoint is null
            ? await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(ct).ConfigureAwait(false)
            : await FromIdAsync(endpoint.Id, ct).ConfigureAwait(false);
        if (device is null || device.BluetoothAddress == address) return device;
        device.Dispose();
        throw new TransportException(L.T("The Bluetooth device changed. Scan and select the radio again."));
    }

    // The UART UUID may be in the scan response. Only use this short active
    // scan for connection setup. Confirmed pairing removal keeps its passive check.
    internal static Task<bool> CheckReconnectAsync(ulong address, BluetoothAddressType type, CancellationToken ct) =>
        IsAdvertisingAsync(address, type, ct, BluetoothLEScanningMode.Active, TimeSpan.FromMilliseconds(1500));

    private static async Task<bool> IsAdvertisingAsync(ulong address, BluetoothAddressType type, CancellationToken ct,
        BluetoothLEScanningMode mode = BluetoothLEScanningMode.Passive, TimeSpan? timeout = null)
    {
        ct.ThrowIfCancellationRequested();
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = mode };
        var started = DateTimeOffset.UtcNow;
        void Received(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementReceivedEventArgs a)
        {
            if (a.BluetoothAddress == address && a.BluetoothAddressType == type && a.Timestamp >= started &&
                a.Advertisement.ServiceUuids.Contains(WinBleTransport.ServiceUuid))
                seen.TrySetResult(true);
        }
        void Stopped(BluetoothLEAdvertisementWatcher _, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        {
            stopped.TrySetResult(args.Error == BluetoothError.Success);
            seen.TrySetResult(false);
        }
        try
        {
            watcher.Received += Received;
            watcher.Stopped += Stopped;
            watcher.Start();
            var found = await seen.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
            if (!found || mode != BluetoothLEScanningMode.Active) return found;

            // Stop() starts shutdown. Keep the event handler until Windows has
            // released this scan before handing the adapter to service discovery.
            ct.ThrowIfCancellationRequested();
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
            return await stopped.Task.WaitAsync(TimeSpan.FromMilliseconds(750), ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally
        {
            watcher.Received -= Received;
            watcher.Stopped -= Stopped;
            if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
        }
    }

    internal static async Task RemoveConfirmedPairingAsync(ConnectionTarget target, CancellationToken ct)
    {
        if (target.Kind != ConnectionKind.Bluetooth) throw new InvalidOperationException();
        var address = WinBleTransport.ParseAddress(target.Address);
        var failure = L.T("Could not verify the selected radio was nearby and disconnected. The Windows pairing was kept.");
        var endpoint = await ResolveAsync(address, ct).ConfigureAwait(false) ?? throw new TransportException(failure);
        using var device = await FromIdAsync(endpoint.Id, ct).ConfigureAwait(false) ?? throw new TransportException(failure);
        if (device.BluetoothAddress != address || device.ConnectionStatus != BluetoothConnectionStatus.Disconnected ||
            !await IsAdvertisingAsync(address, device.BluetoothAddressType, ct).ConfigureAwait(false))
            throw new TransportException(failure);
        var current = await ResolveAsync(address, ct).ConfigureAwait(false);
        if (current?.Id != endpoint.Id || !device.DeviceInformation.Pairing.IsPaired ||
            device.ConnectionStatus != BluetoothConnectionStatus.Disconnected || AppHost.Core.Status != LinkStatus.Failed)
            throw new TransportException(failure);
        ct.ThrowIfCancellationRequested();
        // Once unpair has started, await the definite OS result before opening any new handle.
        var result = await device.DeviceInformation.Pairing.UnpairAsync().AsTask().ConfigureAwait(false);
        if (result.Status != DeviceUnpairingResultStatus.Unpaired)
            throw new TransportException(L.F("Windows could not remove the pairing ({0}).", result.Status));
        AppHost.Core.Log.Info("BLE", "User confirmed replacement of the selected pairing. Windows removed it.");
    }
}
