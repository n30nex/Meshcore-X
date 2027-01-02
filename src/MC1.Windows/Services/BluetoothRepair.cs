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
    // Approval belongs to this one interactive request, never an address, a profile or
    // a later reconnect. Credentials stay out of persisted ConnectionTarget records.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ConnectionTarget, string> FixedPins = new();
    internal static string? FixedPinFor(ConnectionTarget target) => FixedPins.TryGetValue(target, out var value) ? value : null;

    internal static async Task WithFixedPinAsync(ConnectionTarget target, string pin, Func<Task> connect)
    {
        if (target.Kind != ConnectionKind.Bluetooth || pin.Length != 6 || !pin.All(char.IsAsciiDigit))
            throw new InvalidOperationException(L.T("Enter a six-digit fixed PIN or let Windows ask for the current PIN."));
        FixedPins.Add(target, pin);
        try { await connect(); }
        finally { FixedPins.Remove(target); }
    }

    internal static async Task<bool> ConnectAsync(ConnectionTarget target, CancellationToken ct = default,
        string? expectedRadio = null, string? fixedPin = null)
    {
        var core = AppHost.Core;
        Task Open() => expectedRadio == null ? core.ConnectAsync(target, ct) : core.ConnectProfileAsync(expectedRadio, target, ct);
        Task Connect() => fixedPin == null ? Open() : WithFixedPinAsync(target, fixedPin, Open);
        if (target.Kind != ConnectionKind.Bluetooth || AppHost.Bluetooth is not IBluetoothPairingRepair windows ||
            AppHost.Dialogs is not DialogService dialogs)
        {
            await Connect();
            return true;
        }

        async Task<bool> Confirm()
        {
            var address = target.Address.Replace(":", "").Replace("-", "");
            var suffix = address.Length >= 4 ? address[^4..] : address;
            var message = L.F("Windows lost {0} (address ending in {1}). Close other radio apps first. Pair again removes this pairing for all Windows apps. Have the current radio PIN ready.", target.DisplayName ?? L.T("MeshCore radio"), suffix);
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
