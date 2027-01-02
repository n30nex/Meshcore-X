#if !XCAN_ANDROID_SHARED
using System.IO.Ports;
#endif
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace MeshCore;

/// <summary>A byte-frame link to a companion radio (USB serial, TCP/WiFi, Bluetooth LE, or a mock).</summary>
public interface IMeshTransport : IAsyncDisposable
{
    /// <summary>Human-readable description, e.g. "COM5" or "192.168.1.20:5000".</summary>
    string Description { get; }
    bool IsConnected { get; }
    bool SupportsPipelinedReads { get; }

    /// <summary>Frames received from the radio. A fresh reader is created by every successful <see cref="ConnectAsync"/>;
    /// it completes when the link drops.</summary>
    ChannelReader<byte[]> Received { get; }

    Task ConnectAsync(CancellationToken ct = default);
    Task DisconnectAsync();
    Task SendAsync(byte[] payload, CancellationToken ct = default);
}

public class TransportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A rejected BLE handshake needs user action, even if the first write triggered it.</summary>
public sealed class BluetoothPairingException(string message, Exception? inner = null) : TransportException(message, inner);

/// <summary>Framing used by the USB-serial and TCP companion firmware:
/// app→radio: '&lt;' + u16 LE length + payload; radio→app: '&gt;' + u16 LE length + payload.</summary>
public static class FrameCodec
{
    public const byte OutboundDelimiter = 0x3C; // '<'
    public const byte InboundDelimiter = 0x3E;  // '>'
    public const int HeaderSize = 3;

    public static byte[] Encode(byte[] payload, byte delimiter = OutboundDelimiter)
    {
        var frame = new byte[HeaderSize + payload.Length];
        frame[0] = delimiter;
        frame[1] = (byte)(payload.Length & 0xFF);
        frame[2] = (byte)((payload.Length >> 8) & 0xFF);
        Array.Copy(payload, 0, frame, HeaderSize, payload.Length);
        return frame;
    }
}

/// <summary>Stateful decoder that buffers partial frames.</summary>
public sealed class FrameDecoder(byte delimiter = FrameCodec.InboundDelimiter, int maxFrame = 4096)
{
    private readonly List<byte> _buffer = new();

    public IReadOnlyList<byte[]> Decode(ReadOnlySpan<byte> data)
    {
        // Read complete frames straight from the transport. Only a split frame
        // needs to be joined to the next read, and only its suffix is retained.
        var buffered = _buffer.Count != 0;
        if (buffered)
        {
            _buffer.AddRange(data);
            data = CollectionsMarshal.AsSpan(_buffer);
        }

        List<byte[]>? frames = null;
        while (!data.IsEmpty)
        {
            var start = data.IndexOf(delimiter);
            if (start < 0) { data = default; break; }
            data = data[start..];
            if (data.Length < FrameCodec.HeaderSize) break;
            var len = data[1] | (data[2] << 8);
            if (len > maxFrame) { data = data[1..]; continue; } // resync on garbage
            if (data.Length < FrameCodec.HeaderSize + len) break;
            (frames ??= []).Add(data.Slice(FrameCodec.HeaderSize, len).ToArray());
            data = data[(FrameCodec.HeaderSize + len)..];
        }

        if (buffered) _buffer.RemoveRange(0, _buffer.Count - data.Length);
        else if (!data.IsEmpty) _buffer.AddRange(data);
        return frames is null ? Array.Empty<byte[]>() : frames;
    }

    public void Reset() => _buffer.Clear();
}

/// <summary>Base class for stream transports (serial, TCP) that use <see cref="FrameCodec"/>.</summary>
public abstract class StreamTransportBase : IMeshTransport
{
    private sealed class Link
    {
        private int _closed;
        internal readonly Stream Source;
        internal readonly Channel<byte[]> Frames;
        internal readonly CancellationTokenSource Stop = new();
        internal readonly CancellationToken Token;
        internal readonly SemaphoreSlim WriteLock = new(1, 1);
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task Reader = Task.CompletedTask;

        internal Link(Stream stream, Channel<byte[]> frames)
        {
            Source = stream;
            Frames = frames;
            Token = Stop.Token;
        }

        internal bool Open => Volatile.Read(ref _closed) == 0;
        internal bool BeginClose() => Interlocked.Exchange(ref _closed, 1) == 0;
    }

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private volatile Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
    private volatile Link? _current;
    protected Stream? Stream;

    public abstract string Description { get; }
    public bool IsConnected => _current is { Open: true };
    public virtual bool SupportsPipelinedReads => true;
    public ChannelReader<byte[]> Received => _channel.Reader;

    /// <summary>Raised once when the link drops unexpectedly (reader thread, or the writer when a write finds the link
    /// dead). The received-frames reader is completed first, so the session's receive loop ends.</summary>
    public event Action<Exception?>? Disconnected;

    /// <summary>When the last unexpected connection loss was observed (Swift passes this time to its disconnection handler).</summary>
    public DateTimeOffset? DisconnectedAt { get; private set; }

    protected abstract Task<Stream> OpenAsync(CancellationToken ct);
    protected abstract void Close();

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current is { } previous)
            {
                if (previous.Open) return;
                await previous.Finished.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            _channel.Writer.TryComplete();
            _channel = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
            try
            {
                Stream = await OpenAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                var link = _current = new Link(Stream, _channel);
                link.Reader = Task.Run(() => ReadLoop(link));
            }
            catch
            {
                _channel.Writer.TryComplete();
                Stream = null;
                try { Close(); } catch { /* Preserve the setup error. */ }
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    private async Task ReadLoop(Link link)
    {
        var decoder = new FrameDecoder();
        var buffer = new byte[4096];
        Exception? error = null;
        try
        {
            while (link.Open)
            {
                var n = await link.Source.ReadAsync(buffer, link.Token).ConfigureAwait(false);
                if (n <= 0) break;
                foreach (var frame in decoder.Decode(buffer.AsSpan(0, n)))
                    link.Frames.Writer.TryWrite(frame);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex; }
        finally { EndLink(link, unexpected: true, error); }
    }

    // A late read or write belongs to its original stream. Exactly one owner
    // closes it, and the next open waits for that close before reusing the port.
    private void EndLink(Link link, bool unexpected, Exception? error)
    {
        if (!link.BeginClose()) return;
        try
        {
            if (unexpected) DisconnectedAt = DateTimeOffset.UtcNow;
            link.Frames.Writer.TryComplete();
            link.Stop.Cancel();
            Stream = null;
            try { Close(); } catch { /* The stream may already be closed. */ }
        }
        finally
        {
            link.Stop.Dispose();
            link.Finished.TrySetResult();
        }
        if (unexpected) Disconnected?.Invoke(error);
    }

    public async Task DisconnectAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_current is { } link)
            {
                EndLink(link, unexpected: false, null);
                await link.Finished.Task.ConfigureAwait(false);
                try { await link.Reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { /* ignore */ }
                _current = null;
            }
            _channel.Writer.TryComplete();
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        if (_current is not { Open: true } link) throw new TransportException("Not connected");
        var frame = FrameCodec.Encode(payload);
        await link.WriteLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!link.Open) throw new TransportException("Not connected");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, link.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await link.Source.WriteAsync(frame, timeout.Token).AsTask().WaitAsync(timeout.Token).ConfigureAwait(false);
            await link.Source.FlushAsync(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
            link.Token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException ex)
        {
            // A partial frame cannot safely be followed by another command.
            var disconnected = !link.Open;
            EndLink(link, unexpected: true, ex);
            ct.ThrowIfCancellationRequested();
            throw new TransportException(disconnected ? "Not connected" : "Write timed out", ex);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            EndLink(link, unexpected: true, ex);
            throw new TransportException("Write failed: " + ex.Message, ex);
        }
        finally { link.WriteLock.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }
}

/// <summary>Companion radio over WiFi (TCP, default port 5000).</summary>
public sealed class TcpTransport(string host, int port) : StreamTransportBase
{
    /// <summary>Companion WiFi TCP port (firmware <c>TCP_PORT</c> default; the radio CLI cannot read it).</summary>
    public const int DefaultPort = 5000;

    private TcpClient? _client;
    public string Host { get; } = host;
    public int Port { get; } = port;
    public override string Description => Host.Contains(':') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    protected override async Task<Stream> OpenAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await client.ConnectAsync(Host, Port, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new TransportException($"Timed out connecting to {Description}", new TimeoutException("TCP connect timed out"));
        }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new TransportException($"Could not connect to {Description}: {ex.Message}", ex);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        _client = client;
        return client.GetStream();
    }

    protected override void Close()
    {
        _client?.Close();
        _client = null;
    }
}

#if !XCAN_ANDROID_SHARED
/// <summary>Companion radio over USB serial (115200 baud, 8N1).</summary>
public sealed class SerialTransport(string portName, int baudRate = 115200) : StreamTransportBase
{
    private SerialPort? _port;
    public string PortName { get; } = portName;
    public override string Description => PortName;

    public static string[] AvailablePorts()
    {
        string[] ports;
        try { ports = SerialPort.GetPortNames(); }
        catch { ports = []; }
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
            return ports.Distinct().OrderBy(p => p.Length).ThenBy(p => p).ToArray();

        // Some drivers expose callout devices that aren't returned by GetPortNames.
        string[] extra;
        try
        {
            extra = OperatingSystem.IsMacOS()
                ? Directory.GetFiles("/dev", "cu.*")
                : [.. Directory.GetFiles("/dev", "ttyACM*"), .. Directory.GetFiles("/dev", "ttyUSB*")];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { extra = []; }
        return UnixPorts(ports.Concat(extra));
    }

    internal static string[] UnixPorts(IEnumerable<string> names)
    {
        // On macOS cu.* is the outgoing side of tty.* and won't wait for carrier.
        var ports = names.ToHashSet(StringComparer.Ordinal);
        return ports.Where(p => !p.StartsWith("/dev/tty.", StringComparison.Ordinal) || !ports.Contains("/dev/cu." + p[9..]))
            .Where(p => p is not ("/dev/cu.Bluetooth-Incoming-Port" or "/dev/tty.Bluetooth-Incoming-Port"
                or "/dev/cu.debug-console" or "/dev/tty.debug-console"))
            .OrderByDescending(IsUsbPort)
            .ThenBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal).ToArray();
    }

    public static bool IsUsbPort(string name) =>
        name.StartsWith("/dev/ttyACM", StringComparison.Ordinal) || name.Contains("usb", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("/dev/cu.SLAB_", StringComparison.Ordinal);

    protected override Task<Stream> OpenAsync(CancellationToken ct)
    {
        var port = new SerialPort(PortName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = true,
            RtsEnable = true,
            ReadTimeout = SerialPort.InfiniteTimeout,
            WriteTimeout = 5000,
        };
        try
        {
            port.Open();
            port.DiscardInBuffer();
            _port = port;
            return Task.FromResult(port.BaseStream);
        }
        catch (Exception ex)
        {
            port.Dispose();
            throw new TransportException($"Could not open {PortName}: {ex.Message}", ex);
        }
    }

    protected override void Close()
    {
        try { _port?.Close(); } catch { /* ignore */ }
        _port?.Dispose();
        _port = null;
    }
}

#endif

/// <summary>In-memory transport for tests: frames written by the app are handed to <see cref="OnSend"/>,
/// and the test can inject radio frames with <see cref="Inject"/>.</summary>
public sealed class MockTransport : IMeshTransport
{
    private Channel<byte[]> _channel = Channel.CreateUnbounded<byte[]>();
    public List<byte[]> Sent { get; } = new();
    public Func<byte[], IEnumerable<byte[]>>? OnSend { get; set; }
    public string Description => "mock";
    public bool IsConnected { get; private set; }
    public bool SupportsPipelinedReads { get; set; } = true;
    public ChannelReader<byte[]> Received => _channel.Reader;

    public Task ConnectAsync(CancellationToken ct = default)
    {
        _channel = Channel.CreateUnbounded<byte[]>();
        IsConnected = true;
        return Task.CompletedTask;
    }

    public Task DisconnectAsync()
    {
        IsConnected = false;
        _channel.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public async Task SendAsync(byte[] payload, CancellationToken ct = default)
    {
        if (!IsConnected) throw new TransportException("Not connected");
        lock (Sent) Sent.Add(payload);
        if (OnSend is not null)
            foreach (var reply in OnSend(payload)) _channel.Writer.TryWrite(reply);
        TaskCompletionSource? held = null;
        lock (_holdLock)
        {
            if (_parkNextSend)
            {
                _parkNextSend = false;
                held = _held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        if (held is not null) await held.Task.ConfigureAwait(false);
    }

    private readonly object _holdLock = new();
    private bool _parkNextSend, _failHeldSend;
    private TaskCompletionSource? _held;

    /// <summary>Parks the next send (after it is recorded in <see cref="Sent"/>) until <see cref="ReleaseHeldSend"/>, so a
    /// test can inject a reply or a loss before the write returns.</summary>
    public void HoldNextSend() { lock (_holdLock) _parkNextSend = true; }

    /// <summary>The parked send throws <see cref="TransportException"/> when released.</summary>
    public void FailHeldSend() { lock (_holdLock) _failHeldSend = true; }

    /// <summary>True while a send is parked by <see cref="HoldNextSend"/>.</summary>
    public bool SendIsWaiting { get { lock (_holdLock) return _held is not null; } }

    /// <summary>Resumes the parked send (a no-op when nothing is parked).</summary>
    public void ReleaseHeldSend()
    {
        TaskCompletionSource? held;
        bool fail;
        lock (_holdLock)
        {
            held = _held;
            _held = null;
            _parkNextSend = false;
            fail = _failHeldSend;
            _failHeldSend = false;
        }
        if (fail) held?.TrySetException(new TransportException("simulated send failure"));
        else held?.TrySetResult();
    }

    public void Inject(byte[] frame) => _channel.Writer.TryWrite(frame);
    public void SimulateDrop() { IsConnected = false; _channel.Writer.TryComplete(); }
    public ValueTask DisposeAsync() => new(DisconnectAsync());
}
