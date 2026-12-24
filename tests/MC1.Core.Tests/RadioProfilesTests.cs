using System.Text.Json;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Simulation;
using Xunit;

namespace MC1.Core.Tests;

public sealed class RadioProfilesTests
{
    private static readonly ConnectionTarget Network = RadioLinkRules.WifiTarget("192.0.2.1", 5000);

    [Fact]
    public async Task NameAndIconAreLocalAndSurviveSettingsReload()
    {
        await using var fixture = new AppFixture();
        var app = fixture.App;
        var usb = new ConnectionTarget(ConnectionKind.Serial, "USB-test");
        var record = new RadioRecord { Id = new string('A', 64), Name = "Original", PublicKey = new byte[32],
            LastConnection = JsonSerializer.Serialize(usb) };
        app.Db.UpsertRadio(record);
        var bluetooth = new ConnectionTarget(ConnectionKind.Bluetooth, "AABBCCDDEEFF");
        app.Settings.Update(s => s.RadioLinks[record.Id] = new SavedRadioLinks { Bluetooth = bluetooth });
        app.SaveRadioProfile(record.Id, "  Field kit  ", "Compass");
        var roundTrip = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(app.Settings.Current))!;
        var links = roundTrip.RadioLinks[record.Id];
        Assert.Equal("Field kit", links.Nickname);
        Assert.Equal("Compass", links.Icon);
        Assert.Equal(usb, links.Usb);
        Assert.Equal(bluetooth, links.Bluetooth);
        Assert.Equal(record.Id, app.RadioIdFor(usb));
        Assert.Equal("Original", app.Db.GetRadio(record.Id)!.Name);
        Assert.Throws<ArgumentException>(() => app.SaveRadioProfile(record.Id, "name\nsecond", "Home"));
        Assert.Throws<ArgumentException>(() => app.SaveRadioProfile(record.Id, "name", "Unknown"));
        Assert.Equal("Field kit", app.RadioNickname(record.Id));
        app.SaveRadioProfile(record.Id, "", "Home");
        Assert.Null(app.RadioNickname(record.Id));
        app.ForgetRadio(record.Id);
        Assert.False(app.Settings.Current.RadioLinks.ContainsKey(record.Id));
    }

    [Fact]
    public void UsbHasItsOwnRowAndDoesNotReplaceNetworkLinks()
    {
        var usb = new ConnectionTarget(ConnectionKind.Serial, "USB-test");
        var links = new SavedRadioLinks { Bluetooth = new(ConnectionKind.Bluetooth, "test"), Wifi = Network, Usb = usb };
        var offline = RadioLinkRules.Rows(null, links, null);
        Assert.Equal(3, offline.Count);
        Assert.All(offline, row => Assert.True(row.CanSwitch));
        var live = RadioLinkRules.Rows(usb, links, null);
        var serial = Assert.Single(live, r => r.Kind == ConnectionKind.Serial);
        Assert.True(serial.IsLive);
        Assert.False(serial.CanSwitch);
        Assert.Equal("USB-test", serial.Address);
        Assert.True(links.Contains(usb));
        Assert.False(links.Contains(Network with { Port = 5001 }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticNetworkRecoveryPinsTheOriginalIdentity(bool sameRadio)
    {
        await using var fixture = new AppFixture();
        await using var other = new SimulatedRadio(seed: 27, chatter: false);
        var app = fixture.App;
        int calls = 0;
        app.TcpTransportFactory = _ => Interlocked.Increment(ref calls) == 1 || sameRadio ? fixture.Radio : other;
        app.Settings.Update(s => s.AutoReconnect = true);
        await app.ConnectAsync(Network);
        var original = app.RadioId!;
        app.SaveRadioProfile(original, "Backpack", "Antenna");
        fixture.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => app.CanRetryNow));
        app.RetryConnectionNow();
        Assert.True(await AppFixture.Eventually(() => sameRadio ? app.IsReady : app.Status == LinkStatus.Failed));
        Assert.Equal(2, calls);
        Assert.Equal(original, Assert.Single(app.Db.GetRadios()).Id);
        Assert.Equal("Backpack", app.RadioNickname(original));
        await app.DisconnectAsync();
        app.RetryConnectionNow();
        Assert.Equal(LinkStatus.Disconnected, app.Status);
        Assert.False(app.CanRetryNow);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ReusedEndpointCannotSyncIntoSavedProfile()
    {
        await using var fixture = new AppFixture();
        await using var other = new SimulatedRadio(seed: 51, chatter: false);
        var app = fixture.App;
        app.TcpTransportFactory = _ => fixture.Radio;
        await app.ConnectAsync(Network);
        var id = app.RadioId!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.ConnectProfileAsync(id, Network with { Port = 5001 }));
        Assert.True(app.IsReady);
        await app.DisconnectAsync();
        app.TcpTransportFactory = _ => other;
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => app.ConnectProfileAsync(id, Network));
        Assert.Single(app.Db.GetRadios());
        Assert.Null(app.Session);
        Assert.False(other.IsConnected);
        // A deliberate new connection through the normal picker may claim a reused endpoint.
        await app.ConnectAsync(Network);
        Assert.NotEqual(id, app.RadioId);
        Assert.False(app.RadioLinksFor(id)!.Contains(Network));
        Assert.Equal(app.RadioId, app.RadioIdFor(Network));
    }
}
