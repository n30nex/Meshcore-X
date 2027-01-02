using System.Diagnostics;
using System.Text;
using MC1.Windows.Platform.Unix;
using MeshCore;

internal static class UnixBluetoothChecks
{
    // Exercise the real process pipes and reader loop without an adapter or a radio.
    private static Process Helper(string script) => Process.Start(new ProcessStartInfo("/bin/sh")
    {
        ArgumentList = { "-c", script.ReplaceLineEndings("\n") },
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        StandardInputEncoding = new UTF8Encoding(false),
        StandardOutputEncoding = Encoding.UTF8
    }) ?? throw new InvalidOperationException("Could not start the fake BLE helper.");

    private static async Task Expect<T>(Task operation) where T : Exception
    {
        try { await operation; }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var ct = timeout.Token;
        const string echo = """
            echo '{"event":"ready"}'
            while IFS= read -r frame; do
                printf '{"event":"rx","data":"%s"}\n' "$frame"
                echo '{"event":"sent"}'
            done
            """;
        var script = echo;
        await using var radio = new UnixBleTransport("Test companion", () => Helper(script));
        await radio.ConnectAsync(ct);
        var first = radio.Received;
        byte[] packet = [0, 10, 13, 255, 128];
        await radio.SendAsync(packet, ct);
        if (!radio.IsConnected || !(await first.ReadAsync(ct)).SequenceEqual(packet))
            throw new InvalidOperationException("Bluetooth frame changed in transit.");
        await radio.DisconnectAsync();
        await first.Completion.WaitAsync(ct);
        if (radio.IsConnected) throw new InvalidOperationException("Connection survived disconnect.");
        await Expect<TransportException>(radio.SendAsync(packet, ct));

        script = """echo '{"event":"error","message":"Bluetooth disabled"}'""";
        await Expect<TransportException>(radio.ConnectAsync(ct));
        // The reason is a machine-readable event. Text containing "pairing"
        // on an unrelated failure must not disable automatic recovery.
        script = """echo '{"event":"error","message":"Pairing timed out"}'""";
        try { await radio.ConnectAsync(ct); throw new InvalidOperationException("Expected timeout."); }
        catch (TransportException ex) when (ex is not BluetoothPairingException) { }
        script = """echo '{"event":"error","reason":"pairing"}'""";
        await Expect<BluetoothPairingException>(radio.ConnectAsync(ct));
        script = """
            echo '{"event":"ready"}'
            read -r frame
            echo '{"event":"error","reason":"pairing"}'
            """;
        await radio.ConnectAsync(ct);
        await Expect<BluetoothPairingException>(radio.SendAsync(packet, ct));
        if (radio.IsConnected) throw new InvalidOperationException("Connection survived a refused write.");

        script = "read -r ignored";
        using (var cancel = new CancellationTokenSource())
        {
            var pending = radio.ConnectAsync(cancel.Token);
            cancel.Cancel();
            await Expect<OperationCanceledException>(pending.WaitAsync(ct));
        }

        // EOF before 'sent' must fail the pending write rather than report success.
        script = """
            echo '{"event":"ready"}'
            read -r frame
            """;
        await radio.ConnectAsync(ct);
        await Expect<TransportException>(radio.SendAsync(packet, ct));

        // An RX frame proves the helper saw this write. Cancel before it acknowledges.
        script = """
            echo '{"event":"ready"}'
            read -r frame
            echo '{"event":"rx","data":"AQ=="}'
            read -r ignored
            """;
        await radio.ConnectAsync(ct);
        var previous = radio.Received;
        using (var cancel = new CancellationTokenSource())
        {
            var pending = radio.SendAsync(packet, cancel.Token);
            await previous.ReadAsync(ct);
            cancel.Cancel();
            await Expect<OperationCanceledException>(pending.WaitAsync(ct));
        }
        await previous.Completion.WaitAsync(ct);

        script = echo;
        await radio.ConnectAsync(ct);
        await radio.SendAsync(packet, ct);
        if (radio.Received == previous || !(await radio.Received.ReadAsync(ct)).SequenceEqual(packet))
            throw new InvalidOperationException("Reconnect did not establish a fresh Bluetooth link.");
        Console.WriteLine("Unix BLE checks passed (frames, disconnect, errors, cancellation, reconnect).");
    }
}
