using MC1.Core.Services;
using MC1.Core.Simulation;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BluetoothStartupTests
{
    private static readonly ConnectionTarget Ble = new(ConnectionKind.Bluetooth, "AABBCCDDEEFF", "Demo BLE");

    [Fact]
    public async Task RejectedFirstWriteNeverReplaysPairingOrAppStart()
    {
        await using var f = new AppFixture();
        f.App.RetryBluetoothStartup = true;
        var radio = new MockTransport { OnSend = _ => throw new BluetoothPairingException("Pair in system settings.") };
        int attempts = 0;
        f.App.BluetoothTransportFactory = _ => { attempts++; return radio; };
        var error = await Assert.ThrowsAsync<MeshCoreException>(() => f.App.ConnectAsync(Ble));
        Assert.IsType<BluetoothPairingException>(error.InnerException);
        Assert.Equal(1, attempts);
        Assert.Single(radio.Sent);
        Assert.False(radio.IsConnected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedPairingAfterDropStopsRecoveryAndKeepsReason(bool firstWrite)
    {
        await using var f = new AppFixture();
        f.App.Settings.Update(s => s.AutoReconnect = true);
        const string reason = "Pair in system settings.";
        var rejected = new MockTransport { OnSend = _ => throw new BluetoothPairingException(reason) };
        int attempts = 0;
        f.App.BluetoothTransportFactory = _ => ++attempts switch
        {
            1 => f.Radio,
            2 when firstWrite => rejected,
            _ => throw new BluetoothPairingException(reason)
        };
        await f.App.ConnectAsync(Ble);
        f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => f.App.CanRetryNow));
        f.App.RetryConnectionNow();
        Assert.True(await AppFixture.Eventually(() => f.App.Status == LinkStatus.Failed));
        f.App.ResumeBluetooth();
        Assert.False(await AppFixture.Eventually(() => f.App.CanRetryNow || f.App.Status != LinkStatus.Failed, 250));
        Assert.Equal(reason, f.App.StatusDetail);
        Assert.Equal(2, attempts);
        Assert.Equal(firstWrite ? 1 : 0, rejected.Sent.Count);
        Assert.False(rejected.IsConnected);
        Assert.Null(f.App.Session);
        Assert.True(f.App.Settings.Current.AutoReconnect);
    }

    [Fact]
    public async Task TransientFailureAfterDropStillRetriesTheSameRadio()
    {
        await using var f = new AppFixture();
        f.App.Settings.Update(s => s.AutoReconnect = true);
        int attempts = 0;
        f.App.BluetoothTransportFactory = _ => ++attempts == 2 ? throw new TransportException("Out of range.") : f.Radio;
        await f.App.ConnectAsync(Ble);
        var original = f.App.RadioId;
        f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => f.App.CanRetryNow));
        f.App.RetryConnectionNow();
        Assert.True(await AppFixture.Eventually(() => attempts == 2 && f.App.CanRetryNow));
        f.App.RetryConnectionNow();
        Assert.True(await AppFixture.Eventually(() => f.App.IsReady));
        Assert.Equal(3, attempts);
        Assert.Equal(original, f.App.RadioId);
    }

    [Theory]
    [InlineData(ConnectionKind.Bluetooth, 1, true, true, 1)]
    [InlineData(ConnectionKind.Bluetooth, 1, false, true, 2)]
    [InlineData(ConnectionKind.Bluetooth, 1, true, false, 2)]
    [InlineData(ConnectionKind.Bluetooth, 2, true, true, 4)]
    [InlineData(ConnectionKind.Bluetooth, 8, true, true, 30)]
    [InlineData(ConnectionKind.Serial, 1, false, false, 1)]
    [InlineData(ConnectionKind.Tcp, 1, true, true, 1)]
    public void OnlyUnexpectedWindowsBluetoothLossGetsAnEarlierFirstAttempt(
        ConnectionKind kind, int attempt, bool windows, bool unexpected, int seconds) =>
        Assert.Equal(seconds, MeshApp.ReconnectDelaySeconds(kind, attempt, windows, unexpected));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReconnectDelayIsCancellableAndHonoursRequestedBootGrace(bool reboot)
    {
        await using var f = new AppFixture();
        var attempts = Prepare(f, 0);
        f.App.Settings.Update(s => s.AutoReconnect = true);
        await f.App.ConnectAsync(Ble);
        if (reboot) await f.App.Device.RebootAsync();
        else f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => f.App.CanRetryNow));
        Assert.Contains(!reboot && OperatingSystem.IsWindows() ? "1s" : "2s", f.App.StatusDetail);
        f.App.CancelReconnect();
        f.App.RetryConnectionNow();
        Assert.False(f.App.CanRetryNow);
        Assert.Equal(LinkStatus.Disconnected, f.App.Status);
        Assert.Single(attempts);
    }

    private static List<ConnectionTarget> Prepare(AppFixture f, int drops, SimulatedRadio? replacement = null)
    {
        var app = f.App;
        app.RetryBluetoothStartup = true;
        app.Settings.Update(s => s.AutoReconnect = false);
        var attempts = new List<ConnectionTarget>();
        app.BluetoothTransportFactory = target =>
        {
            attempts.Add(target);
            return attempts.Count == 1 ? f.Radio : replacement ?? f.Radio;
        };
        // Drop the link after identity and time are read, before the contact stream completes.
        app.StatusChanged += () =>
        {
            if (app.Sync?.Phase == "Contacts" && attempts.Count <= drops && f.Radio.IsConnected)
                f.Radio.SimulateDisconnect();
        };
        return attempts;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task HealthyOrRecoveredStartupFinishesSyncOnTheSameRadio(int drops)
    {
        await using var f = new AppFixture();
        var attempts = Prepare(f, drops);
        await f.App.ConnectAsync(Ble);

        Assert.Equal(Enumerable.Repeat(Ble, 1 + drops), attempts);
        Assert.True(f.App.IsReady);
        Assert.Null(f.App.SyncFailure);
        Assert.Equal(f.Radio.SelfPublicKey, Assert.Single(f.App.Db.GetRadios()).PublicKey);
        Assert.NotEmpty(f.App.Contacts.GetAll());
        Assert.True(await AppFixture.Eventually(() => f.App.Db.GetChannelMessages(f.App.RadioId!, 0).Count == 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WakeResumesOnlyTheOriginalRadio(bool matching)
    {
        await using var f = new AppFixture();
        await using var different = new SimulatedRadio(seed: 27, chatter: false);
        var attempts = Prepare(f, 0, matching ? null : different);
        f.App.Settings.Update(s => s.AutoReconnect = true);
        await f.App.ConnectAsync(Ble);
        var original = f.App.RadioId;
        f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => f.App.Status == LinkStatus.Reconnecting));
        f.App.ResumeBluetooth();
        Assert.True(await AppFixture.Eventually(() => matching ? f.App.IsReady : f.App.Status == LinkStatus.Failed));
        Assert.Equal(2, attempts.Count);
        Assert.Equal(original, Assert.Single(f.App.Db.GetRadios()).Id);
        Assert.Equal(matching, f.App.IsReady);
        await f.App.DisconnectAsync();
        f.App.ResumeBluetooth();
        Assert.Equal(LinkStatus.Disconnected, f.App.Status);
    }

    [Fact]
    public async Task TwoContactDropsExhaustTheSingleRetry()
    {
        await using var f = new AppFixture();
        var attempts = Prepare(f, 2);
        var error = await Assert.ThrowsAsync<MeshCoreException>(() => f.App.ConnectAsync(Ble));

        Assert.True(error.Kind is MeshCoreErrorKind.ConnectionLost or MeshCoreErrorKind.NotConnected);
        Assert.Equal([Ble, Ble], attempts);
        Assert.Equal(LinkStatus.Failed, f.App.Status);
        Assert.Null(f.App.Session);
        Assert.False(f.Radio.IsConnected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingRetryPreventsASecondOpen(bool useToolbar)
    {
        await using var f = new AppFixture();
        using var cancel = new CancellationTokenSource();
        var attempts = Prepare(f, 1);
        f.App.StatusChanged += () =>
        {
            if (f.App.Status != LinkStatus.Reconnecting) return;
            if (useToolbar) f.App.CancelReconnect();
            else cancel.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.App.ConnectAsync(Ble, cancel.Token));
        Assert.Single(attempts);
        Assert.Equal(LinkStatus.Disconnected, f.App.Status);
        Assert.Null(f.App.Session);
        Assert.False(f.Radio.IsConnected);
    }

    [Fact]
    public async Task AChangedIdentityOnRetryIsRejectedBeforeRegistration()
    {
        await using var f = new AppFixture();
        await using var other = new SimulatedRadio(seed: 27, chatter: false);
        var attempts = Prepare(f, 1, other);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => f.App.ConnectAsync(Ble));

        Assert.Equal([Ble, Ble], attempts);
        Assert.Equal(LinkStatus.Failed, f.App.Status);
        Assert.Null(f.App.Session);
        Assert.False(other.IsConnected);
        Assert.Equal(f.Radio.SelfPublicKey, Assert.Single(f.App.Db.GetRadios()).PublicKey);
    }
}
