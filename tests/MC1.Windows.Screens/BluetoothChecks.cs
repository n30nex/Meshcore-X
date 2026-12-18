using MC1.Windows.Services;
using MeshCore;

internal static class BluetoothChecks
{
    public static void Run(Action<bool, string> check)
    {
        var recovered = Simulate([new BluetoothUnavailableException("Unreachable"), new ObjectDisposedException("GATT")]);
        check(recovered.Error is null && recovered.Trace == "open cleanup retry delay open cleanup retry delay open" &&
            recovered.Delays.Count == 2 && recovered.Delays[0] > TimeSpan.Zero && recovered.Delays[1] > recovered.Delays[0],
            "Bluetooth discards unreachable and stale handles before each retry and retains the working link");

        var last = new BluetoothUnavailableException("Still unreachable");
        var exhausted = Simulate([new BluetoothUnavailableException("Offline"), new BluetoothUnavailableException("Offline"), last]);
        check(exhausted.Error == last && exhausted.Trace == "open cleanup retry delay open cleanup retry delay open cleanup",
            "Bluetooth stops after three failed attempts and releases the last handle");

        var denied = new TransportException("Pairing rejected");
        var permanent = Simulate([denied]);
        check(permanent.Error == denied && permanent.Trace == "open cleanup",
            "Bluetooth reports permanent pairing failures without retrying");

        var cancelled = Simulate([new OperationCanceledException()]);
        check(cancelled.Error is OperationCanceledException && cancelled.Trace == "open cleanup",
            "Cancelling Bluetooth discovery releases the pending connection");
        var interrupted = Simulate([new BluetoothUnavailableException("Offline")], cancelDelay: true);
        check(interrupted.Error is OperationCanceledException && interrupted.Trace == "open cleanup retry delay",
            "Cancelling Bluetooth backoff prevents another connection attempt");
    }

    private static (Exception? Error, string Trace, List<TimeSpan> Delays) Simulate(Exception[] failures, bool cancelDelay = false)
    {
        using var source = new CancellationTokenSource();
        var trace = new List<string>();
        var delays = new List<TimeSpan>();
        int index = 0;
        Task Open(CancellationToken token)
        {
            trace.Add("open");
            if (index == failures.Length) return Task.CompletedTask;
            var failure = failures[index++];
            if (failure is OperationCanceledException) source.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromException(failure);
        }
        Task Delay(TimeSpan duration, CancellationToken token)
        {
            trace.Add("delay");
            delays.Add(duration);
            if (cancelDelay) source.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
        Exception? error = null;
        try
        {
            BluetoothConnectRetry.RunAsync(Open, () => { trace.Add("cleanup"); return Task.CompletedTask; },
                (_, _) => trace.Add("retry"), source.Token, Delay).GetAwaiter().GetResult();
        }
        catch (Exception ex) { error = ex; }
        return (error, string.Join(" ", trace), delays);
    }
}
