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
    internal static async Task<bool> ConnectAsync(ConnectionTarget target, CancellationToken ct = default)
    {
        var core = AppHost.Core;
        Task Connect() => core.ConnectAsync(target, ct);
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
            var message = L.F("Windows lost the link to {0} (address ending in {1}). Disconnect other clients first. Pair again removes this radio’s Windows pairing for all apps and reconnects with the saved PIN. Have the radio PIN ready in case you need to pair manually.", target.DisplayName ?? L.T("MeshCore radio"), suffix);
            return await dialogs.ConfirmPairingRepair(message);
        }

        async Task Repair()
        {
            AppHost.Main?.ShowToast(L.T("Pair again"), L.T("Checking for the selected radio nearby…"));
            await windows.RemoveConfirmedPairingAsync(target, ct);
        }

        return await RunAsync(Connect, Confirm, Repair, ct);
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
