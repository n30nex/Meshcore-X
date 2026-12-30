using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public class RadioClockTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Theory]
    [InlineData(-5, true)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(120, false)]
    [InlineData(0, false)]
    public async Task SkipsBackwardWritesAndHonoursStartupTolerance(int offset, bool automatic)
    {
        var result = await RadioClock.SyncAsync(_ => Task.FromResult(Now.AddSeconds(offset)),
            (_, _) => throw new InvalidOperationException("Unexpected SET"), () => Now.AddMilliseconds(995), automatic);
        Assert.Equal(offset, result.OffsetSeconds);
        Assert.False(result.WriteAccepted);
        Assert.Equal(Math.Abs(offset) <= 5, result.WithinTolerance);
    }

    [Theory]
    [InlineData(-6, true, 0)]
    [InlineData(-1, false, -1)]
    [InlineData(-60, true, -60)]
    public async Task ReadsAfterSettingAndReportsActualOffset(int initial, bool automatic, int remaining)
    {
        var reads = 0;
        var writes = new List<DateTimeOffset>();
        var result = await RadioClock.SyncAsync(
            _ => Task.FromResult(Now.AddSeconds(reads++ == 0 ? initial : remaining)),
            (time, _) => { writes.Add(time); return Task.CompletedTask; }, () => Now, automatic);
        Assert.Equal(Now, Assert.Single(writes));
        Assert.Equal(2, reads);
        Assert.Equal(initial, result.InitialOffsetSeconds);
        Assert.Equal(remaining, result.OffsetSeconds);
        Assert.True(result.WriteAccepted);
        Assert.Equal(Math.Abs(remaining) <= 5, result.WithinTolerance);
    }

    [Theory]
    [InlineData(6, 5, 5, 5)]
    [InlineData(6, 7, 6, 6)]
    [InlineData(5, 6, 6, 6)]
    [InlineData(6, -15, -15, -15)]
    public async Task BorderlineLeadUsesMedianOfFreshOffsetsWithoutWriting(int first, int second, int third, int expected)
    {
        var samples = new Queue<int>([first, second, third]);
        var now = Now;
        var result = await RadioClock.SyncAsync(_ =>
        {
            now = now.AddSeconds(1);
            return Task.FromResult(now.AddSeconds(samples.Dequeue()));
        }, (_, _) => throw new InvalidOperationException("Unexpected SET"), () => now, automatic: true);
        Assert.Empty(samples);
        Assert.Equal(first, result.InitialOffsetSeconds);
        Assert.Equal(expected, result.OffsetSeconds);
        Assert.Equal(Math.Abs(expected) <= 5, result.WithinTolerance);
        Assert.False(result.WriteAccepted);
    }

    [Fact]
    public async Task CancellingBorderlineReadStopsBeforeThirdSample()
    {
        using var cts = new CancellationTokenSource();
        int count = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RadioClock.SyncAsync(_ =>
        {
            if (++count == 2) cts.Cancel();
            return Task.FromResult(Now.AddSeconds(6));
        }, (_, _) => throw new InvalidOperationException("Unexpected SET"), () => Now, true, cts.Token));
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task ClockAdvancedBeforeWriteIsRereadWithoutRetrying()
    {
        var reads = 0;
        var writes = 0;
        var result = await RadioClock.SyncAsync(
            _ => Task.FromResult(Now.AddSeconds(reads++ == 0 ? -12 : 30)),
            (_, _) => { writes++; throw MeshCoreException.Device((byte)ErrorCode.IllegalArgument); },
            () => Now, automatic: true);
        Assert.Equal(2, reads);
        Assert.Equal(1, writes);
        Assert.False(result.WriteAccepted);
        Assert.False(result.WithinTolerance);
        Assert.Equal(30, result.OffsetSeconds);
    }

    [Fact]
    public async Task RejectionWhileStillBehindIsAnError()
    {
        var rejected = MeshCoreException.Device((byte)ErrorCode.IllegalArgument);
        var error = await Assert.ThrowsAsync<MeshCoreException>(() => RadioClock.SyncAsync(
            _ => Task.FromResult(Now.AddSeconds(-12)), (_, _) => throw rejected, () => Now, automatic: true));
        Assert.Same(rejected, error);
    }

    [Fact]
    public async Task CancellationDuringReadPreventsWrite()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RadioClock.SyncAsync(
            _ => { cts.Cancel(); return Task.FromResult(Now.AddSeconds(-12)); },
            (_, _) => throw new InvalidOperationException("Unexpected SET"), () => Now, true, cts.Token));
    }
}
