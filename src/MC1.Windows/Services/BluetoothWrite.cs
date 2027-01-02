using MeshCore;

namespace MC1.Windows.Services;

internal static class BluetoothWrite
{
    // The session's reply timer starts after the write. A driver can ignore cancellation
    // or never deliver its completion, even when Windows already reported a disconnect.
    internal static async Task<T> WaitAsync<T>(BluetoothNotificationLink link, Func<CancellationToken, Task<T>> start,
        CancellationToken ct, TimeSpan? timeout = null)
    {
        ct.ThrowIfCancellationRequested();
        if (!link.IsActive) throw new TransportException(L.T("Bluetooth connection lost"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(12));
        Task<T>? pending = null;
        try
        {
            pending = start(deadline.Token);
            if (!pending.IsCompleted)
            {
                var first = await Task.WhenAny(pending, link.Frames.Reader.Completion)
                    .WaitAsync(deadline.Token).ConfigureAwait(false);
                if (first != pending) deadline.Cancel();
            }
            deadline.Token.ThrowIfCancellationRequested();
            return await pending.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
            // Delivery is uncertain. Retire only this subscription before releasing
            // the write lock. A late completion cannot acknowledge another frame.
            var wasActive = link.Drop();
            if (pending != null) _ = ObserveAsync(pending);
            ct.ThrowIfCancellationRequested();
            throw new TransportException(wasActive
                ? L.T("Bluetooth did not confirm the write. Reconnect before retrying.")
                : L.T("Bluetooth connection lost"), ex);
        }
    }

    private static async Task ObserveAsync(Task pending)
    {
        try { await pending.ConfigureAwait(false); }
        catch { /* The caller has already left this link. */ }
    }
}
