using System.Net;
using System.Net.Sockets;
using Xunit;

namespace MeshCore.Tests;

public class DesktopTransportTests
{
    private sealed class TestTransport : StreamTransportBase
    {
        public override string Description => "test stream";
        public TestStream Current { get; private set; } = null!;
        protected override Task<Stream> OpenAsync(CancellationToken ct) =>
            Task.FromResult<Stream>(Current = new TestStream());
        protected override void Close() => Current.Dispose();
    }

    private sealed class TestStream : MemoryStream
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            Interlocked.Increment(ref Writes);
            Started.TrySetResult();
            return new ValueTask(Release.Task); // A driver that ignores cancellation.
        }
    }

    [Fact]
    public async Task ABlockedWriteAndItsQueueCannotReachTheNextCompanion()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var ct = timeout.Token;
        await using var transport = new TestTransport();
        var losses = 0;
        transport.Disconnected += _ => Interlocked.Increment(ref losses);
        await transport.ConnectAsync(ct);
        var first = transport.Current;
        var original = transport.Received;
        var sending = transport.SendAsync([1], ct);
        await first.Started.Task.WaitAsync(ct);
        var queued = transport.SendAsync([2], ct);
        await transport.DisconnectAsync().WaitAsync(ct);
        await transport.ConnectAsync(ct);
        first.Release.TrySetResult();
        await Assert.ThrowsAsync<TransportException>(() => sending);
        await Assert.ThrowsAsync<TransportException>(() => queued);
        await original.Completion.WaitAsync(ct);
        Assert.Equal(1, first.Writes);
        Assert.Equal(0, transport.Current.Writes);
        Assert.Equal(0, losses);
        Assert.True(transport.IsConnected);
        transport.Current.Release.TrySetResult();
        await transport.SendAsync([3], ct);
        Assert.Equal(1, transport.Current.Writes);
    }

    [Fact]
    public async Task CancellingAnIncompleteFrameStopsTheStreamExactlyOnce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var cancel = new CancellationTokenSource();
        await using var transport = new TestTransport();
        var losses = 0;
        transport.Disconnected += _ => Interlocked.Increment(ref losses);
        await transport.ConnectAsync(timeout.Token);
        var first = transport.Current;
        var sending = transport.SendAsync([1], cancel.Token);
        await first.Started.Task.WaitAsync(timeout.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending.WaitAsync(timeout.Token));
        first.Release.TrySetResult();
        await transport.Received.Completion.WaitAsync(timeout.Token);
        Assert.False(transport.IsConnected);
        Assert.Equal(1, losses);
        await transport.ConnectAsync(timeout.Token);
        Assert.True(transport.IsConnected);
    }

    [Fact]
    public async Task FailedTcpOpenFinishesTheReaderBeforeAnExplicitRetry()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        await using var link = new TcpTransport("127.0.0.1", port);
        await Assert.ThrowsAsync<TransportException>(() => link.ConnectAsync(ct));
        Assert.False(link.IsConnected);
        await link.Received.Completion.WaitAsync(ct);
        using var accepting = new TcpListener(IPAddress.Loopback, port);
        accepting.Start();
        await link.ConnectAsync(ct);
        using var peer = await accepting.AcceptTcpClientAsync(ct);
        Assert.True(link.IsConnected);
        Assert.False(link.Received.Completion.IsCompleted);
    }

    [Fact]
    public void MacShowsOneOutgoingPortPerRadioAndHidesSystemServices()
    {
        var list = SerialTransport.UnixPorts([
            "/dev/tty.usbmodem101", "/dev/cu.usbmodem101", "/dev/cu.usbmodem101",
            "/dev/cu.Bluetooth-Incoming-Port", "/dev/tty.Bluetooth-Incoming-Port",
            "/dev/cu.debug-console", "/dev/tty.debug-console", "/dev/tty.other"
        ]);
        Assert.Equal(new[] { "/dev/cu.usbmodem101", "/dev/tty.other" }, list);
    }

    [Fact]
    public void LinuxListsUsbRadiosFirstAndKeepsOtherSerialChoices()
    {
        var list = SerialTransport.UnixPorts([
            "/dev/ttyS0", "/dev/ttyUSB10", "/dev/ttyACM0", "/dev/ttyACM0", "/dev/ttyUSB2"
        ]);
        Assert.Equal(new[] { "/dev/ttyACM0", "/dev/ttyUSB2", "/dev/ttyUSB10", "/dev/ttyS0" }, list);
    }

    [Fact]
    public async Task CompanionRecoversAfterFragmentedFrameAndRemoteClose()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var ct = timeout.Token;
        await using var link = new TcpTransport("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        var dropped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        link.Disconnected += _ => dropped.TrySetResult();
        await link.ConnectAsync(ct);
        using (var server = await listener.AcceptTcpClientAsync(ct))
        {
            var stream = server.GetStream();
            await stream.WriteAsync(new byte[] { 62, 2 }, ct);
            await stream.WriteAsync(new byte[] { 0, 1, 2, 62, 1, 0, 3 }, ct);
            Assert.Equal(new byte[] { 1, 2 }, await link.Received.ReadAsync(ct));
            Assert.Equal(new byte[] { 3 }, await link.Received.ReadAsync(ct));
        }
        await dropped.Task.WaitAsync(ct);
        Assert.False(link.IsConnected);
        await link.DisconnectAsync();
        await link.ConnectAsync(ct);
        using var next = await listener.AcceptTcpClientAsync(ct);
        await next.GetStream().WriteAsync(new byte[] { 62, 1, 0, 4 }, ct);
        Assert.Equal(new byte[] { 4 }, await link.Received.ReadAsync(ct));
    }

    [Fact]
    public async Task TcpCompanionExchangesFramesAfterReconnect()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        await using var link = new TcpTransport("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        for (byte i = 1; i <= 2; i++)
        {
            await link.ConnectAsync(ct);
            using var companion = await listener.AcceptTcpClientAsync(ct);
            var stream = companion.GetStream();
            await link.SendAsync([i], ct);
            var request = new byte[4];
            await stream.ReadExactlyAsync(request, ct);
            Assert.Equal(new byte[] { (byte)'<', 1, 0, i }, request);
            await stream.WriteAsync(new byte[] { (byte)'>', 1, 0, i }, ct);
            Assert.Equal(new byte[] { i }, await link.Received.ReadAsync(ct));
            await link.DisconnectAsync();
            Assert.False(link.IsConnected);
        }
    }
}
