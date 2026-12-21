using MC1.Core.Services;
using MC1.Core.Simulation;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BluetoothStartupTests
{
    private static readonly ConnectionTarget Ble = new(ConnectionKind.Bluetooth, "AABBCCDDEEFF", "Demo BLE");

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
