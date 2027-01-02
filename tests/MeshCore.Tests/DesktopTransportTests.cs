using System.Net;
using System.Net.Sockets;
using Xunit;

namespace MeshCore.Tests;

public class DesktopTransportTests
{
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
