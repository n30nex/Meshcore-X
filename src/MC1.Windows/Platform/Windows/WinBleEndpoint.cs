using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MeshCore;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Enumeration;

namespace MC1.Windows.Platform.Windows;

internal static class WinBleEndpoint
{
    internal const string AddressProperty = "System.Devices.Aep.DeviceAddress";

    // A paired LE endpoint is an AssociationEndpoint, not a device interface. In particular
    // the endpoint ID preserves the adapter and public/random address type chosen by Windows.
    private static async Task<DeviceInformation?> ResolveAsync(ulong address, CancellationToken ct)
    {
        var devices = await BluetoothSetup.WaitAsync(token => DeviceInformation.FindAllAsync(
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), new[] { AddressProperty },
            DeviceInformationKind.AssociationEndpoint).AsTask(token), ct).ConfigureAwait(false);
        return devices.SingleOrDefault(d => d.Pairing.IsPaired &&
            d.Properties.TryGetValue(AddressProperty, out var raw) && raw is string s &&
            string.Equals(s.Replace(":", "").Replace("-", ""), address.ToString("X12"), StringComparison.OrdinalIgnoreCase));
    }

    private static Task<BluetoothLEDevice> FromIdAsync(string id, CancellationToken ct) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();
            return await BluetoothLEDevice.FromIdAsync(id).AsTask(ct);
        });

    internal static async Task<BluetoothLEDevice?> OpenAsync(ulong address, BluetoothAddressType? type, CancellationToken ct)
    {
        var endpoint = await ResolveAsync(address, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var device = await BluetoothSetup.WaitAsync(token => endpoint is not null ? FromIdAsync(endpoint.Id, token)
            : type is { } known ? BluetoothLEDevice.FromBluetoothAddressAsync(address, known).AsTask(token)
            : BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(token), ct, d => d?.Dispose()).ConfigureAwait(false);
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
            await seen.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(12), ct).ConfigureAwait(false);
        }
        catch (TimeoutException) { return false; }
        finally
        {
            watcher.Received -= Received;
            try
            {
                // The no-advertisement path needs the same handoff as a hit.
                if (watcher.Status == BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
                if (!stopped.Task.IsCompleted && watcher.Status != BluetoothLEAdvertisementWatcherStatus.Created)
                    await stopped.Task.WaitAsync(TimeSpan.FromMilliseconds(750)).ConfigureAwait(false);
            }
            catch (TimeoutException) { /* Keep a pairing if shutdown was not confirmed. */ }
            finally { watcher.Stopped -= Stopped; }
        }
        ct.ThrowIfCancellationRequested();
        return seen.Task.Result && stopped.Task.IsCompletedSuccessfully && stopped.Task.Result;
    }

    internal static async Task RemoveConfirmedPairingAsync(ConnectionTarget target, CancellationToken ct)
    {
        if (target.Kind != ConnectionKind.Bluetooth) throw new InvalidOperationException();
        var address = WinBleTransport.ParseAddress(target.Address);
        var failure = L.T("Could not verify the selected radio was nearby and disconnected. The Windows pairing was kept.");
        var endpoint = await ResolveAsync(address, ct).ConfigureAwait(false) ?? throw new TransportException(failure);
        using var device = await BluetoothSetup.WaitAsync(token => FromIdAsync(endpoint.Id, token), ct, d => d?.Dispose())
            .ConfigureAwait(false) ?? throw new TransportException(failure);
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
