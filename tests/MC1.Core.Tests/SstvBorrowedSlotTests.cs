using System.Text;
using System.Threading.Channels;
using MC1.Core.Services;
using MC1.Core.Simulation;
using MC1.Core.Sstv;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class SstvBorrowedSlotTests
{
    private const string Reserved = "SSTV temporary";
    private static readonly byte[] Other = Enumerable.Repeat((byte)0x56, 16).ToArray();

    // Use the real app, channel sync, serializer, connection recovery and
    // radio simulator. Drop an install's return path or race a later scan.
    private sealed class Cable(SimulatedRadio radio) : IMeshTransport
    {
        public string Description => radio.Description;
        public bool IsConnected => radio.IsConnected;
        public bool SupportsPipelinedReads => radio.SupportsPipelinedReads;
        public ChannelReader<byte[]> Received => radio.Received;
        public int Connections, Clears, ReplayedFrames;
        public bool LoseInstall, FailClear, ReplaceBeforeClear;
        public readonly TaskCompletionSource<byte> Installed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _recoveryReads;
        private byte _installedIndex;

        public Task ConnectAsync(CancellationToken ct = default)
        {
            Connections++;
            return radio.ConnectAsync(ct);
        }
        public Task DisconnectAsync() => radio.DisconnectAsync();
        public ValueTask DisposeAsync() => radio.DisposeAsync();

        public async Task SendAsync(byte[] f, CancellationToken ct = default)
        {
            if (Connections > 1 && f[0] is 3 or 54 or 62) ReplayedFrames++;
            if (f[0] == 32 && f[2] == 0)
            {
                Clears++;
                if (FailClear) throw new TransportException("Unconfirmed clear");
            }
            if (ReplaceBeforeClear && Connections == 2 && f[0] == 31 && f[1] == _installedIndex &&
                ++_recoveryReads == 2)
                await radio.SendAsync(PacketBuilder.SetChannel(f[1], "Edited", Other), ct);
            await radio.SendAsync(f, ct);
            if (f[0] == 32 && f.AsSpan(2).StartsWith("SSTV temporary"u8) && !Installed.Task.IsCompleted)
            {
                _installedIndex = f[1];
                if (Installed.TrySetResult(f[1]) && LoseInstall) radio.SimulateDisconnect();
            }
        }
    }

    private sealed class Messages : IProgress<string>
    {
        public readonly TaskCompletionSource Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Installed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Report(string message)
        {
            if (!Waiting.TrySetResult()) Installed.TrySetResult();
        }
    }

    private static async Task<(Task Transfer, byte Slot)> Receive(MeshApp app, Cable cable, CancellationToken ct)
    {
        var session = app.Session!;
        await app.Pictures.JoinAsync(session, ct);
        byte group = app.Pictures.CurrentChannel()!.Index;
        using var peer = new S5Link(PrivatePacketMode.Binary);
        var status = new Messages();
        var receive = app.Pictures.ExchangePrivateAsync(session, null, "ykf", (_, _) => Task.FromResult(true), status, ct);
        await status.Waiting.Task.WaitAsync(ct);
        Assert.True(app.Pictures.PrivateText(session, new ChannelMessage(group, 3, 0, DateTimeOffset.UtcNow, "Peer: " + peer.Ping, 0)));
        var slot = await cable.Installed.Task.WaitAsync(ct);
        if (!cable.LoseInstall) await status.Installed.Task.WaitAsync(ct);
        return (receive, slot);
    }

    [Theory]
    [InlineData("exact")]
    [InlineData("lost-readback")]
    [InlineData("renamed")]
    [InlineData("different-key")]
    [InlineData("duplicate")]
    [InlineData("moved")]
    [InlineData("late-edit")]
    [InlineData("failed-clear")]
    [InlineData("manual")]
    public async Task RecoveryCanOnlyRemoveTheSameBorrowedSlotOnce(string scenario)
    {
        await using var f = new AppFixture();
        var app = f.App;
        var cable = new Cable(f.Radio)
        {
            LoseInstall = scenario == "lost-readback", ReplaceBeforeClear = scenario == "late-edit",
            FailClear = scenario == "failed-clear"
        };
        app.SimulatorFactory = () => cable;
        await f.ConnectAsync();
        var first = app.Session!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (transfer, slot) = await Receive(app, cable, stop.Token);
        if (!cable.LoseInstall)
        {
            var held = await first.GetChannelAsync(slot, stop.Token);
            Assert.Equal(Reserved, held.Name);
            Assert.NotEqual((int?)slot, app.Channels.FirstFreeSlot());
            Assert.False(app.Pictures.ObserveBorrowedSlot("another radio", held));
            await app.Channels.RefreshAsync();
            Assert.DoesNotContain(app.Channels.GetAll(), c => c.Idx == slot);
            if (scenario == "renamed") await first.SetChannelAsync(slot, "Edited", held.Secret);
            if (scenario == "different-key") await first.SetChannelAsync(slot, Reserved, Other);
            if (scenario == "duplicate") await first.SetChannelAsync((byte)(slot + 1), "Copy", held.Secret);
            if (scenario == "moved")
            {
                await first.SetChannelAsync((byte)(slot + 1), "Copy", held.Secret);
                await first.SetChannelAsync(slot, "Edited", Other);
            }
            if (scenario == "manual") await app.DisconnectAsync();
            else f.Radio.SimulateDisconnect();
        }
        Assert.True(await AppFixture.Eventually(() => !first.IsRunning));
        stop.Cancel();
        await Assert.ThrowsAsync<InvalidOperationException>(() => transfer);
        if (scenario == "manual") await f.ConnectAsync();
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != first, 20000));
        var after = await app.Session!.GetChannelAsync(slot);
        bool cleared = scenario is "exact" or "lost-readback";
        Assert.Equal(!cleared, after.IsConfigured);
        Assert.Equal(cleared || cable.FailClear ? 1 : 0, cable.Clears);
        Assert.Equal(0, cable.ReplayedFrames);
        await app.Channels.RefreshAsync();
        if (scenario is "different-key" or "late-edit" or "moved")
        {
            Assert.Equal(Other, after.Secret);
            Assert.Equal(Other, app.Channels.GetAll().Single(c => c.Idx == slot).Secret);
            if (scenario == "moved")
            {
                Assert.DoesNotContain(app.Channels.GetAll(), c => c.Idx == slot + 1);
                Assert.NotEqual(slot + 1, app.Channels.FirstFreeSlot());
                Assert.Equal("Copy", (await app.Session.GetChannelAsync((byte)(slot + 1))).Name);
            }
        }
        else
        {
            Assert.DoesNotContain(app.Channels.GetAll(), c => c.Idx == slot || c.Idx == slot + 1);
            Assert.Equal(cleared, slot == app.Channels.FirstFreeSlot());
        }
        if (scenario == "failed-clear")
        {
            cable.FailClear = false;
            var second = app.Session;
            f.Radio.SimulateDisconnect();
            Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != second, 20000));
            Assert.Equal(1, cable.Clears);
            Assert.Equal(Reserved, (await app.Session!.GetChannelAsync(slot)).Name);
            Assert.DoesNotContain(app.Channels.GetAll(), c => c.Idx == slot);
        }
    }

    [Fact]
    public async Task CleanReleaseRevokesEvenForAnIdenticalLaterSlot()
    {
        await using var f = new AppFixture();
        var app = f.App;
        var cable = new Cable(f.Radio);
        app.SimulatorFactory = () => cable;
        await f.ConnectAsync();
        var first = app.Session!;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var (transfer, slot) = await Receive(app, cable, stop.Token);
        var held = await first.GetChannelAsync(slot);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transfer);
        Assert.Equal(1, cable.Clears);
        Assert.False((await first.GetChannelAsync(slot)).IsConfigured);
        await first.SetChannelAsync(slot, held.Name, held.Secret);
        f.Radio.SimulateDisconnect();
        Assert.True(await AppFixture.Eventually(() => app.IsReady && app.Session != first, 20000));
        Assert.Equal(1, cable.Clears);
        Assert.Equal(held.Secret, (await app.Session!.GetChannelAsync(slot)).Secret);
    }

    [Fact]
    public async Task ExistingSlotAndCancelledWritesNeverAcquireAPermit()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var session = f.App.Session!;
        int issued = 0;
        var existing = await session.GetChannelAsync(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.AddChannelIfEmptyAsync(existing, beforeWrite: () => issued++));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            session.AddChannelIfEmptyAsync(new(4, Reserved, Other), stop.Token, () => issued++));
        Assert.Equal(0, issued);
        Assert.Equal(existing.Secret, (await session.GetChannelAsync(1)).Secret);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, 12000)]
    [InlineData(1199999, 1)]
    [InlineData(1200000, 0)]
    public void RecoveryNeverOutlivesItsWindow(long elapsed, int remaining) =>
        Assert.Equal(TimeSpan.FromMilliseconds(remaining), SstvService.BorrowedSlotTimeout(elapsed));

    [Fact]
    public async Task DebugLogHasFrameMetadataOnlyAndDoesNotChangeProtocolTraces()
    {
        await using var f = new AppFixture();
        f.App.Log.DebugEnabled = true;
        await f.ConnectAsync();
        var session = f.App.Session!;
        var marker = Encoding.ASCII.GetBytes("simulated-secret");
        bool rawObserved = false;
        session.FrameTraced += (sent, bytes) => { if (sent && bytes.AsSpan().EndsWith(marker)) rawObserved = true; };
        await session.SetChannelAsync(5, "Diagnostics", marker);
        Assert.Equal(marker, (await session.GetChannelAsync(5)).Secret);
        Assert.True(rawObserved);
        var frameLog = f.App.Log.Snapshot().Where(e => e.Category == "Frame").ToArray();
        Assert.Contains(frameLog, e => e.Message == "→ 0x20, 50 bytes");
        Assert.Contains(frameLog, e => e.Message == "← 0x12, 50 bytes");
        Assert.All(frameLog, e => Assert.Matches("^[→←] 0x[0-9A-F]{2}, [0-9]+ bytes$", e.Message));
        var log = string.Join(Environment.NewLine, Directory.GetFiles(AppPaths.Logs, "*.log").Select(File.ReadAllText));
        Assert.Contains("→ 0x20, 50 bytes", log);
        Assert.DoesNotContain(Convert.ToHexString(marker), log, StringComparison.OrdinalIgnoreCase);
    }
}
