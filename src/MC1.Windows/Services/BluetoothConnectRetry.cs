using MeshCore;

namespace MC1.Windows.Services;

internal sealed class BluetoothUnavailableException(string message) : TransportException(message);

/// <summary>Retry discovery and subscription only, before the session sends any commands.</summary>
internal static class BluetoothConnectRetry
{
    private static bool IsTransient(Exception error) =>
        error is BluetoothUnavailableException or ObjectDisposedException ||
        error.HResult is unchecked((int)0x80000013)  // RO_E_CLOSED
            or unchecked((int)0x8007048F)           // ERROR_DEVICE_NOT_CONNECTED
            or unchecked((int)0x800705B4);          // ERROR_TIMEOUT

    internal static async Task RunAsync(Func<CancellationToken, Task> open, Func<Task> cleanup,
        Action<int, Exception> retrying, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        delay ??= Task.Delay;
        for (int attempt = 1; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await open(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return;
            }
            catch (Exception error)
            {
                // Never keep a service or characteristic from a previous device handle.
                await cleanup().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3 || !IsTransient(error)) throw;
                retrying(attempt + 1, error);
                await delay(TimeSpan.FromSeconds(attempt), ct).ConfigureAwait(false);
            }
        }
    }
}
