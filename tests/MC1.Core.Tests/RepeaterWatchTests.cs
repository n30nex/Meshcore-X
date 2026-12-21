using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class RepeaterWatchTests
{
    [Theory]
    [InlineData(-10d, 1)]
    [InlineData(0d, 2)]
    [InlineData(7d, 3)]
    [InlineData(12d, 4)]
    [InlineData(null, 0)]
    public void BarsExpireAndReturnNeedsAPreviousReading(double? snr, int bars)
    {
        var signal = new RepeaterSignal(1000, snr);
        const long quiet = 1000 + RepeaterSignal.QuietMs;
        Assert.Equal(bars, signal.Bars(quiet - 1));
        Assert.Equal(0, signal.Bars(quiet));
        Assert.True(signal.Quiet(quiet));
        Assert.True(signal.ReturnedAt(quiet));
        Assert.False(signal.ReturnedAt(quiet - 1));
        Assert.False(default(RepeaterSignal).ReturnedAt(quiet));
        Assert.False(new RepeaterSignal(quiet, snr).ReturnedAt(quiet + 10));
        Assert.Equal(0, signal.Bars(999));
    }

    [Fact]
    public void OnlyTheRequestedOneHopCanSupplyDirectionalSignal()
    {
        byte[] target = [0x12, 0x34];
        var outgoing = new TraceHopResult(target, "relay", -2.75);
        var incoming = new TraceHopResult(null, "local", 0);
        var trace = new TraceRunResult(true, [outgoing, incoming], 121, null, target, 2);
        RepeaterProbe Read(TraceRunResult result) => RepeaterProbe.FromTrace("A", "1234", 7, target, result);
        var p = Read(trace);
        Assert.Equal(-2.75, p.ToRepeater);
        Assert.Equal(0, p.ToRadio);
        Assert.Equal(7, p.StartedMs);
        Assert.True(p.Replied);
        Assert.Throws<InvalidOperationException>(() => Read(trace with { Hops = [outgoing] }));
        Assert.Throws<InvalidOperationException>(() => Read(trace with { Hops = [outgoing, outgoing, incoming] }));
        Assert.Throws<InvalidOperationException>(() => Read(trace with { Hops = [outgoing with { Hash = [0x12, 0x35] }, incoming] }));
        Assert.Throws<InvalidOperationException>(() => Read(trace with { Hops = [outgoing, incoming with { Snr = double.NaN }] }));
        Assert.Throws<InvalidOperationException>(() => Read(trace with { Success = false, Error = "send failed" }));
        var timeout = Read(trace with { Success = false, TimedOut = true, Hops = [] });
        Assert.False(timeout.Replied);
        Assert.Null(timeout.ToRadio);
        Assert.Null(timeout.ToRepeater);
    }

    [Fact]
    public async Task WidenHashesToAvoidEvenBlockedCollisionsAndRejectAmbiguousPaths()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        void Add(byte last, bool blocked) => db.UpsertContact(new ContactRecord
        {
            RadioId = "a", Type = (int)ContactType.Repeater, Name = "Tower",
            PublicKey = [0x12, 0x34, 0x56, last, .. new byte[28]], IsBlocked = blocked
        });
        Add(1, false);
        Add(2, true);
        var index = RepeaterIndex.Load(db, "a");
        var key = Assert.Single(index.Repeaters).Key;
        Assert.Throws<InvalidOperationException>(() => MeshApp.ProbeMode(index, key, 0, false));
        Assert.Equal(2, MeshApp.ProbeMode(index, key, 0, true));
        Assert.Throws<InvalidOperationException>(() => MeshApp.ProbeMode(index, "12345602" + new string('0', 56), 0, true));
    }

    [Fact]
    public async Task SimulatedRadioEmitsOneMatchedResultAndLimitsAirtime()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var app = f.App;
        var key = app.Contacts.GetAll().First(c => c.ContactType == ContactType.Repeater).PublicKeyHex;
        var radio = app.RadioId!;
        var samples = new List<RepeaterProbe>();
        app.RepeaterProbeCompleted += samples.Add;
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunRepeaterProbeAsync("other", key, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.RunRepeaterProbeAsync(radio, key, new CancellationToken(true)));
        Assert.Empty(samples);
        var pending = app.RunRepeaterProbeAsync(radio, key, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunRepeaterProbeAsync(radio, key, default));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Replied);
        Assert.NotNull(result.ToRadio);
        Assert.Equal(key, result.PublicKeyHex, ignoreCase: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.RunRepeaterProbeAsync(radio, key, default));
        Assert.Equal(result, Assert.Single(samples));
    }

    [Fact]
    public async Task DisconnectedRadioDoesNotRecordAMissOrUseAReplacementSession()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var app = f.App;
        var key = app.Contacts.GetAll().First(c => c.ContactType == ContactType.Repeater).PublicKeyHex;
        var samples = new List<RepeaterProbe>();
        app.RepeaterProbeCompleted += samples.Add;
        var old = app.Session!;
        var pending = app.RunRepeaterProbeAsync(app.RadioId!, key, default);
        await Task.Delay(150);
        await app.DisconnectAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.Tools.RunTraceOnSessionAsync(old, [1], 0, default));
        Assert.Empty(samples);
    }

    [Fact]
    public async Task CancelledProbeNeverBecomesAMissedSurveyPoint()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var app = f.App;
        var key = app.Contacts.GetAll().First(c => c.ContactType == ContactType.Repeater).PublicKeyHex;
        var samples = new List<RepeaterProbe>();
        app.RepeaterProbeCompleted += samples.Add;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => app.RunRepeaterProbeAsync(app.RadioId!, key, cts.Token));
        Assert.Empty(samples);
    }
}
