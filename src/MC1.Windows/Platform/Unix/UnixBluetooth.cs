using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MeshCore;

namespace MC1.Windows.Platform.Unix;

// One local helper per scan or GATT connection. The OS handles pairing and PIN entry.
// A radio identifier is an opaque CoreBluetooth UUID on macOS and a BlueZ address on Linux.
internal sealed class UnixBluetooth : IBluetoothScanner
{
    public static void Initialize(MeshApp core)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;
        AppHost.Bluetooth = new UnixBluetooth();
        core.BluetoothTransportFactory = target =>
            new UnixBleTransport(target.DisplayName ?? target.Address, () => Start(target.Address));
    }

    private static string Helper => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsMacOS() ? "xcan-ble" : "ble.py");

    private static string? Unavailable()
    {
        if (!File.Exists(Helper)) return "This build is missing its Bluetooth helper. Reinstall the complete package.";
        if (OperatingSystem.IsLinux() && !File.Exists("/usr/bin/python3"))
            return "Install python3, python3-bleak and BlueZ to use Bluetooth on Linux.";
        return null;
    }

    public Task<string?> CheckAvailabilityAsync() => Task.FromResult(Unavailable());

    private static Process Start(string? address = null)
    {
        if (Unavailable() is { } problem) throw new TransportException(problem);
        var info = new ProcessStartInfo(OperatingSystem.IsMacOS() ? Helper : "/usr/bin/python3")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        if (OperatingSystem.IsLinux())
        {
            info.ArgumentList.Add("-I"); // Ignore working directory, user site and PYTHON* overrides.
            info.ArgumentList.Add("-B");
            info.ArgumentList.Add(Helper);
        }
        info.ArgumentList.Add(address == null ? "scan" : "connect");
        if (address != null) info.ArgumentList.Add(address);
        return Process.Start(info) ?? throw new TransportException("Unable to start Bluetooth.");
    }

    internal static async Task StopAsync(Process process)
    {
        try
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
            if (!process.HasExited)
            {
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException) { if (!process.HasExited) process.Kill(); }
            }
        }
        catch (InvalidOperationException) { /* Already exited. */ }
        finally { process.Dispose(); }
    }

    internal sealed record Message(
        string @event, string? address, string? name, int? rssi, string? data, string? message, string? reason = null);

    internal static async Task<Message> ReadAsync(Process process, CancellationToken ct = default)
    {
        var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
        if (line == null) throw new TransportException("Bluetooth disconnected. Make sure the radio is nearby.");
        var item = JsonSerializer.Deserialize<Message>(line) ?? throw new TransportException("Invalid Bluetooth response.");
        if (item is { @event: "error", reason: "pairing" })
            throw new BluetoothPairingException(L.T("Check Bluetooth permissions and pairing in system settings, then reconnect."));
        if (item.@event == "error") throw new TransportException(item.message ?? "Bluetooth unavailable.");
        return item;
    }

    public async Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var process = Start();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var item = await ReadAsync(process, ct).ConfigureAwait(false);
                if (item is { @event: "device", address: { Length: > 0 } address })
                    onFound(new BleDeviceInfo(address, item.name ?? "MeshCore", item.rssi, false));
            }
        }
        finally { await StopAsync(process).ConfigureAwait(false); }
    }
}

internal sealed class UnixBleTransport(string description, Func<Process> start) : IMeshTransport
{
    private sealed class Link(Process process)
    {
        public readonly Process Process = process;
        public readonly Channel<byte[]> Frames = Channel.CreateUnbounded<byte[]>();
        public readonly TaskCompletionSource Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? Write;
        public Task Reader = Task.CompletedTask;
    }

    private readonly SemaphoreSlim _writes = new(1, 1);
    private Link? _current;
    public string Description => description;
    public bool SupportsPipelinedReads => false;
    public bool IsConnected => Volatile.Read(ref _current) is { Ready.Task.IsCompletedSuccessfully: true, Reader.IsCompleted: false };
    public ChannelReader<byte[]> Received => _current!.Frames.Reader;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        if (IsConnected) return;
        await DisconnectAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var link = new Link(start());
        _current = link;
        link.Reader = ReceiveAsync(link);
        try
        {
            await link.Ready.Task.WaitAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (link != _current || link.Reader.IsCompleted) throw new TransportException("Bluetooth is disconnected.");
        }
        catch (TimeoutException ex)
        {
            await CloseAsync(link).ConfigureAwait(false);
            throw new TransportException(L.T("Bluetooth timed out. Check for a pairing prompt in system settings."), ex);
        }
        catch
        {
            await CloseAsync(link).ConfigureAwait(false);
            throw;
        }
    }

    private static async Task ReceiveAsync(Link link)
    {
        Exception failure;
        try
        {
            while (true)
            {
                var item = await UnixBluetooth.ReadAsync(link.Process).ConfigureAwait(false);
                switch (item.@event)
                {
                    case "ready": link.Ready.TrySetResult(); break;
                    case "rx": link.Frames.Writer.TryWrite(Convert.FromBase64String(item.data!)); break;
                    case "sent": Volatile.Read(ref link.Write)?.TrySetResult(); break;
                }
            }
        }
        catch (Exception ex) { failure = ex; }
        link.Ready.TrySetException(failure);
        Volatile.Read(ref link.Write)?.TrySetException(failure);
        link.Frames.Writer.TryComplete();
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        var link = Volatile.Read(ref _current) ?? throw new TransportException("Bluetooth is disconnected.");
        await _writes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref link.Write, ack);
            if (link != _current || !IsConnected) throw new TransportException("Bluetooth is disconnected.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            await link.Process.StandardInput.WriteLineAsync(Convert.ToBase64String(payload).AsMemory(), timeout.Token).ConfigureAwait(false);
            await ack.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            await CloseAsync(link).ConfigureAwait(false);
            throw new TransportException(L.T("Bluetooth did not confirm the write. Reconnect before retrying."), ex);
        }
        catch
        {
            // Never allow a late acknowledgment to complete a subsequent write.
            await CloseAsync(link).ConfigureAwait(false);
            throw;
        }
        finally { _writes.Release(); }
    }

    private async Task CloseAsync(Link link)
    {
        if (Interlocked.CompareExchange(ref _current, null, link) != link) return;
        await UnixBluetooth.StopAsync(link.Process).ConfigureAwait(false);
        await link.Reader.ConfigureAwait(false);
    }

    public Task DisconnectAsync() => _current is { } link ? CloseAsync(link) : Task.CompletedTask;
    public ValueTask DisposeAsync() => new(DisconnectAsync());
}
