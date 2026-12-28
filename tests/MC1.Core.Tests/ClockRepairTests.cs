using MC1.Core.Services;
using MC1.Core.Simulation;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class ClockRepairTests
{
    private const uint Offset = 300380;
    private sealed class ObserveWait(Action<int> onTick) : IProgress<int>
    {
        public void Report(int seconds) => onTick(seconds);
    }

    [Fact]
    public async Task BuzzerBuildRestartsOnceForSmallLeadAndVerifiesWithAutoReconnectOff()
    {
        await using var f = new AppFixture();
        var app = f.App;
        app.Settings.Update(s => s.AutoReconnect = false);
        f.Radio.ClockFirmware = "v1.19.0-a292187-bz";
        f.Radio.SeedClockForTest(350, 0, 7);
        await f.ConnectAsync();
        var id = app.RadioId;
        var original = app.Session;
        Assert.True(app.IsRadioClockAhead);
        var plan = await app.ReviewClockRepairAsync();
        Assert.Equal(0, plan.Affected);
        Assert.Equal(0, f.Radio.ClockRestarts);
        await app.RepairClockAsync(plan);
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != original, 15000));
        Assert.True(app.ClockReading!.WithinTolerance);
        Assert.Contains("350 contacts verified", app.ClockRepairStatus);
        Assert.Equal(id, app.RadioId);
        Assert.Equal(1, f.Radio.ClockRestarts);
        Assert.Equal(0, f.Radio.ClockUpdates);
        Assert.False(app.Settings.Current.AutoReconnect);
        f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => app.Session == null));
        await Task.Delay(2500);
        Assert.Equal(LinkStatus.Disconnected, app.Status);
    }

    [Theory]
    [InlineData("v1.19.0-a292187-bz", 300380, true)]
    [InlineData("v1.19.0-a292187-x", 7, false)]
    public async Task ClockReviewBlocksLargeFutureDatesOnBuzzerAndUnknownBuilds(string version, int skew, bool supported)
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = version;
        f.Radio.SeedClockForTest(6, 1, (uint)skew);
        await f.ConnectAsync();
        Assert.Equal(supported, f.App.CanRepairClock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.App.ReviewClockRepairAsync());
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Theory]
    [InlineData("v1.19.0-a292187-bz", 17)]
    [InlineData("v1.19.0-a292187", 16)]
    public async Task RecentContactOnFastRadioOffersOnlyACancellableRestart(string version, int skew)
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = version;
        f.Radio.SeedClockForTest(6, 1, (uint)skew);
        await f.ConnectAsync();
        var plan = await f.App.ReviewClockRepairAsync();
        Assert.Equal(0, plan.Affected);
        Assert.Equal(0, f.Radio.ClockRestarts);
        using var stop = new CancellationTokenSource();
        var waiting = new ObserveWait(seconds => { if (seconds > 0) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.App.RepairClockAsync(plan, ct: stop.Token, waiting: waiting));
        Assert.True(stop.IsCancellationRequested);
        Assert.True(f.App.IsReady);
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
        Assert.False(Directory.Exists(Path.Combine(f.Root, "ClockBackups")));
    }

    [Fact]
    public async Task ConfirmedRestartWaitsForRecentDateThenVerifiesWithoutEdits()
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = "v1.19.0-a292187-bz";
        f.Radio.SeedClockForTest(6, 0, 17);
        await f.ConnectAsync();
        var app = f.App;
        var session = app.Session!;
        var id = app.RadioId;
        // The latest contact is two seconds in the future while the radio leads by 17.
        f.Radio.SeedClockForTest(6, 1, 2);
        await session.SetTimeAsync(DateTimeOffset.UtcNow.AddSeconds(17));
        var plan = await app.ReviewClockRepairAsync();
        Assert.Equal(0, plan.Affected);
        var countdown = new List<int>();
        await app.RepairClockAsync(plan, waiting: new ObserveWait(countdown.Add));
        Assert.True(countdown.Count >= 2);
        Assert.Equal(0, countdown[^1]);
        Assert.Equal(countdown.OrderDescending(), countdown);
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != session, 15000));
        Assert.True(app.ClockReading!.WithinTolerance);
        Assert.Equal(id, app.RadioId);
        Assert.Contains("6 contacts verified", app.ClockRepairStatus);
        Assert.Equal(1, f.Radio.ClockRestarts);
        Assert.Equal(0, f.Radio.ClockUpdates);
    }

    [Fact]
    public async Task ReSyncRefreshesFastClockWithoutRestartingOrRewritingContacts()
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = "v1.19.0-a292187-bz";
        f.Radio.SeedClockForTest(6, 0, 11);
        await f.ConnectAsync();
        Assert.True(f.App.IsRadioClockAhead);
        await f.App.ResyncAsync();
        Assert.True(f.App.IsRadioClockAhead);
        Assert.True(f.App.CanRepairClock);
        // The clock was corrected outside XCAN while the session stayed open.
        f.Radio.SeedClockForTest(6, 0, 0);
        await f.App.ResyncAsync();
        Assert.True(f.App.ClockReading!.WithinTolerance);
        Assert.False(f.App.CanRepairClock);
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Fact]
    public async Task NewAdvertDuringCountdownStartsAnotherCancellableWaitWithoutEditingContacts()
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = "v1.19.0-a292187-bz";
        f.Radio.SeedClockForTest(6, 0, 11);
        await f.ConnectAsync();
        var plan = await f.App.ReviewClockRepairAsync();
        f.Radio.SeedClockForTest(6, 1, 2);
        await f.App.Session!.SetTimeAsync(DateTimeOffset.UtcNow.AddSeconds(11));
        using var stop = new CancellationTokenSource();
        var updated = false;
        var waiting = new ObserveWait(seconds =>
        {
            if (seconds == 0 && !updated)
            {
                updated = true;
                f.Radio.SeedClockForTest(6, 1, 11);
            }
            else if (updated && seconds > 0) stop.Cancel();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.App.RepairClockAsync(plan, ct: stop.Token, waiting: waiting));
        Assert.True(updated && stop.IsCancellationRequested);
        Assert.True(f.App.IsReady);
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Fact]
    public async Task StartupClockCannotCertifyAChangedClockAfterTheContactRead()
    {
        await using var f = new AppFixture();
        f.Radio.ClockFirmware = "v1.19.0-a292187-bz";
        f.Radio.SeedClockForTest(6, 0, 11);
        await f.ConnectAsync();
        var app = f.App;
        var original = app.Session;
        var plan = await app.ReviewClockRepairAsync();
        var advanced = false;
        app.StatusChanged += () =>
        {
            if (advanced || app.Session == original || app.Sync?.Phase != "Contacts" || app.ClockReading?.WithinTolerance != true) return;
            f.Radio.SeedClockForTest(6, 0, 11);
            advanced = true;
        };
        await app.RepairClockAsync(plan);
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != original, 15000));
        Assert.True(advanced);
        Assert.True(app.IsRadioClockAhead);
        Assert.Contains("still need attention", app.ClockRepairStatus);
        Assert.Equal(1, f.Radio.ClockRestarts);
        Assert.Equal(0, f.Radio.ClockUpdates);
    }

    [Fact]
    public async Task CorrectedClockClearsStaleReviewWithoutReboot()
    {
        await using var f = new AppFixture();
        f.Radio.SeedClockForTest(6, 0, 17);
        await f.ConnectAsync();
        Assert.True(f.App.CanRepairClock);
        await f.App.Session!.SetTimeAsync(DateTimeOffset.UtcNow);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.App.ReviewClockRepairAsync());
        Assert.True(f.App.ClockReading!.WithinTolerance);
        Assert.False(f.App.CanRepairClock);
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Theory]
    [InlineData(350, 59)]
    [InlineData(6, 0)]
    [InlineData(0, 0)]
    public async Task FirstConnectionCanReviewRepairAndVerifyAfterReboot(int total, int affected)
    {
        await using var f = new AppFixture();
        var app = f.App;
        Assert.Empty(app.Db.GetRadios());
        f.Radio.SeedClockForTest(total, affected, Offset);
        await f.ConnectAsync();
        Assert.True(app.IsRadioClockAhead);
        Assert.True(app.CanRepairClock);
        var id = app.RadioId!;
        var before = (await app.Session!.GetContactsAsync()).Contacts.ToDictionary(c => c.Id);
        var plan = await app.ReviewClockRepairAsync();
        Assert.Equal(total, plan.Total);
        Assert.Equal(affected, plan.Affected);
        Assert.Equal(0, f.Radio.ClockUpdates);
        Assert.Equal(0, f.Radio.ClockRestarts);
        var previous = app.Session;
        await app.RepairClockAsync(plan);
        Assert.Equal(affected, f.Radio.ClockUpdates);
        Assert.Equal(1, f.Radio.ClockRestarts);
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != previous, 20000));
        Assert.Equal(id, app.RadioId);
        Assert.True(app.ClockReading!.WithinTolerance);
        Assert.Contains("verified", app.ClockRepairStatus);
        Assert.False(app.CanRepairClock);
        var after = await app.Session!.GetContactsAsync();
        Assert.Equal(total, after.Contacts.Count);
        if (affected > 2)
        {
            var times = after.Contacts.Where(c => before[c.Id].LastModified > DateTimeOffset.UtcNow)
                .OrderBy(c => before[c.Id].LastModified).Select(c => c.LastModified).ToList();
            Assert.Equal(times.OrderBy(t => t), times);
            Assert.True(times.First() < times.Last());
        }
        Assert.Equal(total, app.Db.GetContacts(id).Count);
        Assert.True(app.Db.GetRadio(id)!.LastContactSync <= DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach (var contact in after.Contacts)
        {
            var old = before[contact.Id];
            Assert.Equal(old.PublicKey, contact.PublicKey);
            Assert.Equal(old.OutPath, contact.OutPath);
            Assert.Equal(old, contact with { PublicKey = old.PublicKey, OutPath = old.OutPath, LastModified = old.LastModified });
            if (old.LastModified < DateTimeOffset.UtcNow) Assert.Equal(old.LastModified, contact.LastModified);
            else Assert.True(contact.LastModified <= DateTimeOffset.UtcNow);
        }
        var folder = Path.Combine(f.Root, "ClockBackups");
        if (affected == 0) Assert.False(Directory.Exists(folder));
        else
        {
            var backup = NodeConfigService.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(folder))));
            Assert.Equal(ConfigSections.Contacts, NodeConfigService.SectionsIn(backup));
            Assert.Null(backup.PrivateKey);
            Assert.Equal(total, backup.Contacts!.Count);
            foreach (var entry in backup.Contacts)
                Assert.Equal(before[entry.PublicKey].LastModified.ToUnixTimeSeconds(), (long)entry.LastModified);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.RepairClockAsync(plan));
        Assert.Equal(1, f.Radio.ClockRestarts);
    }

    [Fact]
    public async Task ReviewNeverAuthorizesAnotherSessionOrIdentity()
    {
        await using var f = new AppFixture();
        f.Radio.SeedClockForTest(6, 1, Offset);
        await f.ConnectAsync();
        var plan = await f.App.ReviewClockRepairAsync();
        await f.App.DisconnectAsync();
        Assert.Null(f.App.ClockReading);
        var other = new SimulatedRadio(seed: 27, chatter: false);
        other.SeedClockForTest(6, 1, Offset);
        f.App.SimulatorFactory = () => other;
        await f.ConnectAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.App.RepairClockAsync(plan));
        Assert.Equal(0, other.ClockUpdates + other.ClockRestarts + f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Fact]
    public async Task FailedReadbackStopsWithoutRebootOrRetry()
    {
        await using var f = new AppFixture();
        f.Radio.SeedClockForTest(6, 2, Offset);
        f.Radio.IgnoreClockUpdate = true;
        await f.ConnectAsync();
        var plan = await f.App.ReviewClockRepairAsync();
        await Assert.ThrowsAsync<MeshCoreException>(() => f.App.RepairClockAsync(plan));
        Assert.Equal(1, f.Radio.ClockUpdates);
        Assert.Equal(0, f.Radio.ClockRestarts);
        Assert.True(f.App.IsReady);
    }

    [Fact]
    public async Task NormalSyncUnknownFirmwareAndCancelledReviewNeverWriteContacts()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        await f.App.Session!.SetTimeAsync(DateTimeOffset.UtcNow.AddSeconds(Offset));
        Assert.False((await f.App.Device.SyncClockAsync()).WithinTolerance);
        Assert.False(f.App.CanRepairClock);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.App.ReviewClockRepairAsync());
        await f.App.DisconnectAsync();
        f.Radio.SeedClockForTest(6, 2, Offset);
        await f.ConnectAsync();
        var plan = await f.App.ReviewClockRepairAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            f.App.RepairClockAsync(plan, ct: new CancellationToken(true)));
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }

    [Fact]
    public async Task BackupFailurePreventsAnyWrite()
    {
        await using var f = new AppFixture();
        f.Radio.SeedClockForTest(6, 1, Offset);
        await f.ConnectAsync();
        File.WriteAllText(Path.Combine(f.Root, "ClockBackups"), "occupied");
        var plan = await f.App.ReviewClockRepairAsync();
        await Assert.ThrowsAsync<IOException>(() => f.App.RepairClockAsync(plan));
        Assert.Equal(0, f.Radio.ClockUpdates + f.Radio.ClockRestarts);
    }
}
