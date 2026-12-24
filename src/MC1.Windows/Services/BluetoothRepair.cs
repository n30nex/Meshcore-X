using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

internal interface IBluetoothPairingRepair
{
    Task RemoveConfirmedPairingAsync(ConnectionTarget target, CancellationToken ct);
}

/// <summary>Only interactive Connect and Reconnect may offer to renew a failed pairing.</summary>
internal static class BluetoothRepair
{
    internal static async Task<bool> ConnectAsync(ConnectionTarget target, CancellationToken ct = default,
        string? expectedRadio = null)
    {
        var core = AppHost.Core;
        Task Connect() => expectedRadio == null ? core.ConnectAsync(target, ct) : core.ConnectProfileAsync(expectedRadio, target, ct);
        if (target.Kind != ConnectionKind.Bluetooth || AppHost.Bluetooth is not IBluetoothPairingRepair windows ||
            AppHost.Dialogs is not DialogService dialogs)
        {
            await Connect();
            return true;
        }

        async Task<bool> Confirm()
        {
            var pin = core.Settings.Current.BluetoothPin;
            if (pin.Length != 6 || !pin.All(char.IsAsciiDigit))
                throw new InvalidOperationException(L.T("Enter the six-digit radio PIN in Connect before pairing again."));
            var address = target.Address.Replace(":", "").Replace("-", "");
            var suffix = address.Length >= 4 ? address[^4..] : address;
            var message = L.F("Windows lost {0} (address ending in {1}). Close other radio apps first. Pair again removes this pairing for all Windows apps, then tries the saved PIN. Keep the PIN ready in case you need to pair manually.", target.DisplayName ?? L.T("MeshCore radio"), suffix);
            return await dialogs.ConfirmPairingRepair(message);
        }

        async Task Repair()
        {
            AppHost.Main?.ShowToast(L.T("Pair again"), L.T("Checking for the selected radio nearby…"));
            try { await windows.RemoveConfirmedPairingAsync(target, ct); }
            catch (Exception ex) when (BluetoothFailure.NeedsMessage(ex))
            {
                ct.ThrowIfCancellationRequested();
                core.Log.Warn("BLE", $"Pairing removal failed ({BluetoothFailure.Diagnostic(ex)}).");
                throw new MeshCore.TransportException(L.T("Windows couldn’t update the pairing. Check Bluetooth settings before trying again."), ex);
            }
        }

        try { return await RunAsync(Connect, Confirm, Repair, ct); }
        catch (Exception ex) when (BluetoothFailure.NeedsMessage(ex))
        {
            // A failure after opening the BLE transport can also reach the reconnect dialog.
            ct.ThrowIfCancellationRequested();
            core.Log.Warn("BLE", $"Interactive connection failed ({BluetoothFailure.Diagnostic(ex)}).");
            throw BluetoothFailure.Explain(ex);
        }
    }

    internal static async Task<bool> RunAsync(Func<Task> connect, Func<Task<bool>> confirm, Func<Task> repair, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try { await connect(); }
        catch (BluetoothUnavailableException ex) when (ex.PairedLinkDropped)
        {
            ct.ThrowIfCancellationRequested();
            if (!await confirm()) return false;
            ct.ThrowIfCancellationRequested();
            await repair();
            ct.ThrowIfCancellationRequested();
            await connect();
        }
        return true;
    }
}
