using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public class ContactCursorTests
{
    private const long Epoch = 1_800_000_000;
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(Epoch);

    private static ContactCursor Start(long stored = Epoch - 30, bool force = false, int count = 3,
        long latest = Epoch - 30, bool ahead = false, bool repair = false) =>
        ContactCursor.Begin(stored, count, latest, Now, 100, force, ahead, repair);

    private static MeshContact Frame(byte key, int seconds) =>
        new([key, .. new byte[31]], ContactType.Chat, 1, ContactFlags.None, 0, [], "Station",
            Now.AddHours(8), 0, 0, Now.AddSeconds(seconds));

    private static ContactFetchResult Snapshot(int end, params MeshContact[] contacts) =>
        new(contacts, contacts.Length, Now.AddSeconds(end));

    [Theory]
    [InlineData(long.MinValue)]
    [InlineData(-1L)]
    [InlineData(0L)]
    [InlineData(Epoch + 1)]
    [InlineData(Epoch + 302728)]
    [InlineData(long.MaxValue)]
    public void CorruptOrFutureCursorForcesMergeOnlyEvenAfterClockReset(long stored)
    {
        var cursor = Start(stored);
        Assert.Null(cursor.Since);
        var result = Snapshot(-120, Frame(1, -120));
        var next = cursor.Finish(result, Now.AddSeconds(2), false);
        Assert.Equal((Epoch - 120, false, false), next);
        Assert.Equal(Now.AddSeconds(-121), Start(next.Watermark).Since);
    }

    [Fact]
    public void DeltaOverlapsOneSecondAndIgnoresFutureEnd()
    {
        var cursor = Start();
        Assert.Equal(Now.AddSeconds(-31), cursor.Since);
        Assert.Equal(Now.AddSeconds(-1), Start(Epoch).Since);
        Assert.Equal((Epoch - 30, false, false), cursor.Finish(Snapshot(0), Now, false));
        Assert.Equal((Epoch - 30, false, false), cursor.Finish(Snapshot(302728, Frame(1, 302728)), Now, false));
        Assert.Equal((Epoch - 12, false, false), cursor.Finish(Snapshot(302728, Frame(1, -12), Frame(2, 5)), Now, false));
        Assert.Equal((Epoch - 8, false, false), cursor.Finish(Snapshot(-8, Frame(1, -8)), Now, false));
    }

    [Fact]
    public void FullRecoveryUsesObservedTimeAndPreservesRawRadioData()
    {
        var cursor = Start(force: true);
        var future = Frame(1, 302728);
        var result = Snapshot(302728, future, Frame(2, -60), Frame(3, -90));
        Assert.Equal((Epoch - 60, false, false), cursor.Finish(result, Now, false));
        Assert.Equal((0L, false, false), cursor.Finish(Snapshot(302728, future), Now, false));
        Assert.Equal((Epoch - 60, false, false), cursor.Finish(result with { LastModified = null }, Now, false));
        Assert.Equal(Now.AddSeconds(302728), result.Contacts[0].LastModified);
        Assert.Equal(Now.AddHours(8), result.Contacts[0].LastAdvertisement);
    }

    [Fact]
    public void OnlyTrustedFullSnapshotsMayPrune()
    {
        var snapshot = Snapshot(-15, Frame(1, -15));
        Assert.True(Start(force: true).Finish(snapshot, Now, false).Prune);
        Assert.True(Start(count: 100).Finish(snapshot, Now, false).Prune);
        Assert.False(Start().Finish(snapshot, Now, false).Prune);
        Assert.False(Start(force: true).Finish(snapshot, Now, true).Prune);
        Assert.False(Start(force: true, ahead: true).Finish(snapshot, Now, false).Prune);
        var repair = Start(repair: true);
        Assert.Null(repair.Since);
        Assert.False(repair.Finish(snapshot, Now, false).Prune);
    }

    [Theory]
    [InlineData(5, 5, 0, true)]
    [InlineData(6, 0, 0, false)]
    [InlineData(0, 6, 0, false)]
    [InlineData(0, 0, 1, false)]
    public void CheckBothTablesAndTerminalTimeBeforePruning(int local, int fetched, int end, bool prune)
    {
        var cursor = Start(force: true, latest: Epoch + local);
        var result = Snapshot(end, Frame(1, fetched), Frame(2, -55));
        var decision = cursor.Finish(result, Now, false);
        Assert.Equal(prune, decision.Prune);
        Assert.True(decision.Watermark <= Epoch);
    }

    [Fact]
    public void IncompleteFullReadForcesAnotherFullReadAndNeverPrunes()
    {
        var cursor = Start(force: true);
        var one = Snapshot(-8, Frame(1, -8));
        foreach (var incomplete in new[]
        {
            one with { ReportedTotal = 2 }, one with { ReportedTotal = null },
            Snapshot(-8, Frame(1, -8), Frame(1, -10)), Snapshot(-8)
        })
        {
            var decision = cursor.Finish(incomplete, Now, false);
            Assert.Equal((0L, false, true), decision);
            Assert.Null(Start(decision.Watermark).Since);
        }
        Assert.False(Start(0, count: 0).Finish(new([], 0, DateTimeOffset.UnixEpoch), Now, false).Incomplete);
    }
}
