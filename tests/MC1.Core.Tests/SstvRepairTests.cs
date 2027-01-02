using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using MC1.Core.Sstv;
using Xunit;

namespace MC1.Core.Tests;

public sealed class SstvRepairTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    // A static, valid 16px image with different-sized legal WebP metadata.
    private static SstvImage Picture(int length)
    {
        var sample = Convert.FromBase64String("UklGRj4AAABXRUJQVlA4IDIAAADQAQCdASoQABAAAUAmJaACdLoB+AADsAD+8JCj/4cp8OU+HKf8OU/9QZ8tD5aH63AAAA==");
        var data = new byte[length];
        sample.CopyTo(data, 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), length - 8);
        "JUNK"u8.CopyTo(data.AsSpan(sample.Length));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(sample.Length + 4), length - sample.Length - 8);
        new Random(315).NextBytes(data.AsSpan(sample.Length + 8));
        return new(data, 16, 16);
    }

    [Theory]
    [InlineData(false, PictureRoute.Regional)]
    [InlineData(true, PictureRoute.Regional)]
    [InlineData(false, PictureRoute.Nearby)]
    [InlineData(true, PictureRoute.Nearby)]
    public void Incomplete26Of32CanRequestSixAndVerifyAfterReopen(bool recovery, PictureRoute route)
    {
        var src = Picture(recovery ? 3000 : 4096);
        var mini = Picture(210);
        var tx = new SstvPicture(src, "Maple", recovery, mini);
        int count = tx.NextCount;
        var frames = tx.ReserveBatch();
        Assert.Equal(count, frames.Count);
        var path = route == PictureRoute.Nearby ? (byte)255 : (byte)3;
        var rx = new SstvReceiver();
        Assert.Null(rx.Push(frames[1], Now, path));
        Assert.Null(rx.Push(frames[0], Now, path));
        Assert.Empty(rx.Incomplete(Now));
        // Classic loses one piece in each of two intact parity groups
        // and three in each of the other groups, including the final piece.
        foreach (var f in frames.Skip(2))
        {
            if (f[12] == 2 && f[13] is 2 or 10 or 16 or 17 or 23 or 26 or 29 or 31) continue;
            if (f[12] == 5 && (f[13] is 1 or 14 || f[13] >= 26 && f[13] < 32 || f[13] >= 34)) continue;
            Assert.Null(rx.Push(f, Now, path)?.Image);
        }
        var pending = Assert.Single(rx.Incomplete(Now));
        Assert.Equal(26, pending.Received);
        Assert.Equal(32, pending.Required);
        Assert.Equal(2, recovery ? pending.RepairSymbols : pending.Repaired);
        Assert.Equal(mini.Bytes, pending.Preview!.Bytes);
        var restart = new SstvReceiver();
        var state = restart.Restore(rx.Export(Now), Now.AddMinutes(1))!;
        Assert.Equal(path, state.Path);
        Assert.Equal(mini.Bytes, state.Preview!.Bytes);
        Assert.Equal(pending.Missing, state.Missing);
        var request = SstvRepairRequest.Parse(SstvRepairRequest.Encode(state, route, "#YKF"))!;
        Assert.Equal(6, request.Needed);
        Assert.Equal(recovery ? 0 : 6, BitOperations.PopCount(request.Missing));
        var grant = new SstvRepairOffer(tx, route, "ykf", Now);
        if (route == PictureRoute.Regional) Assert.Empty(grant.Reserve(request, route, "yyz", Now.AddMinutes(1)));
        Assert.Empty(grant.Reserve(request, route == PictureRoute.Nearby ? PictureRoute.Regional : PictureRoute.Nearby, "ykf", Now));
        var repair = grant.Reserve(request, route, "#ykf", Now.AddMinutes(1));
        Assert.Equal(6, repair.Count);
        if (recovery) Assert.All(repair, f => Assert.True(f[13] >= 48));
        else Assert.Equal(new byte[] { 16, 17, 23, 26, 29, 31 }, repair.Select(f => f[13]));
        var result = repair.Select(f => restart.Push(f, Now.AddMinutes(1), path)).Single(x => x?.Image != null)!;
        Assert.Equal(src.Bytes, result.Image!.Bytes);
        Assert.Empty(restart.Incomplete(Now.AddMinutes(1)));
        Assert.Empty(grant.Reserve(request, route, "ykf", Now.AddMinutes(3)));
    }

    [Fact]
    public void ValidatedBrowserFixturesRoundTripTheRequestBody()
    {
        using var fixtures = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "broadcast-repair-vectors.json")));
        foreach (var v in fixtures.RootElement.GetProperty("requests").EnumerateArray())
        {
            var frame = Convert.FromHexString(v.GetProperty("frame").GetString()!);
            var request = SstvRepairRequest.Parse(frame)!;
            Assert.Equal(v.GetProperty("coded").GetBoolean(), request.Recovery);
            Assert.Equal(v.GetProperty("needed").GetInt32(), request.Needed);
            Assert.Equal(v.GetProperty("id").GetString(), request.Id);
            Assert.Equal(v.GetProperty("mask").GetUInt32(), request.Missing);
            Assert.Equal(v.GetProperty("description").GetBoolean(), request.NeedsDescription);
            var route = v.GetProperty("route").GetString() == "direct" ? PictureRoute.Nearby : PictureRoute.Regional;
            int k = request.Recovery ? SstvWire.Plan(request.Size).K : (request.Size + 127) / 128;
            var state = new SstvUpdate(request.Id, null, k - request.Needed, k, 0, request.Recovery,
                NeedsDescription: request.NeedsDescription) { Missing = request.Missing, PictureBytes = request.Size };
            var rebuilt = SstvRepairRequest.Encode(state, route, "#ykf");
            // The fresh per-request nonce and corresponding CRC may differ.
            Assert.Equal(frame[..24], rebuilt[..24]);
            Assert.Equal(frame[28..32], rebuilt[28..32]);
            Assert.Null(new SstvReceiver().Push(frame, Now));
            for (int i = 0; i < frame.Length; i++)
            {
                var bad = frame.ToArray();
                bad[i] ^= 1;
                Assert.Null(SstvRepairRequest.Parse(bad));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoReplyAfterExpiryOnWrongPictureOrPastFourBoundedRounds(bool recovery)
    {
        var tx = new SstvPicture(Picture(4096), "Maple", recovery);
        var frames = tx.ReserveBatch();
        var rx = new SstvReceiver();
        var state = rx.Push(frames[0], Now)!;
        var grant = new SstvRepairOffer(tx, PictureRoute.Regional, "#ykf", Now);
        SstvRepairRequest Request(SstvUpdate s) =>
            SstvRepairRequest.Parse(SstvRepairRequest.Encode(s, PictureRoute.Regional, "ykf"))!;
        Assert.Empty(grant.Reserve(Request(state with { Id = "0000000000000000" }), PictureRoute.Regional, "ykf", Now));
        Assert.Empty(grant.Reserve(Request(state), PictureRoute.Regional, "ykf", Now.AddMinutes(20)));
        Assert.Empty(grant.Reserve(Request(state), PictureRoute.Regional, "ykf", Now.AddSeconds(-1)));
        Assert.Equal(4, grant.Remaining);
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(12, grant.Reserve(Request(state), PictureRoute.Regional, "ykf", Now.AddMinutes(i)).Count);
            Assert.Empty(grant.Reserve(Request(state), PictureRoute.Regional, "ykf", Now.AddMinutes(i).AddSeconds(8)));
        }
        Assert.Equal(0, grant.Remaining);
        Assert.Empty(grant.Reserve(Request(state), PictureRoute.Regional, "ykf", Now.AddMinutes(5)));
    }

    [Fact]
    public void CorruptThumbnailAndMalformedRequestsCannotCompleteOrTriggerThePicture()
    {
        var tx = new SstvPicture(Picture(4096), "Maple", false, Picture(180));
        var frames = tx.ReserveBatch();
        var rx = new SstvReceiver();
        static byte[] Patch(byte[] a, int at, byte v)
        {
            byte[] b = [..a];
            b[at] = v;
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(b.Length - 4), SstvWire.Crc(b.AsSpan(0, b.Length - 4)));
            return b;
        }
        Assert.Null(rx.Push(Patch(frames[0], 21, (byte)(frames[0][21] ^ 1)), Now));
        Assert.Null(rx.Push(frames[1], Now));
        var state = rx.Push(frames[2], Now)!;
        Assert.Null(state.Preview);
        var data = SstvRepairRequest.Encode(state, PictureRoute.Nearby, "");
        foreach (int index in new[] {12,13,16,17,18,19}) Assert.Null(SstvRepairRequest.Parse(Patch(data, index, 99)));
        Assert.Null(SstvRepairRequest.Parse(Patch(data, 20, 0)));
        Assert.Null(SstvRepairRequest.Parse(data.AsSpan(1)));
        Assert.Null(rx.Push(data, Now));
        Assert.NotNull(rx.Push(frames[0], Now)?.Preview);
        Assert.Null(rx.Latest(Now.AddMinutes(20)));
        Assert.Empty(rx.Export(Now.AddMinutes(20)));
    }

    [Fact]
    public void CanRecoverJustTheMissingPictureDescriptionWithoutResendingAnyData()
    {
        var image = Picture(330);
        var picture = new SstvPicture(image, "Waterloo", false);
        var frames = picture.ReserveBatch();
        var rx = new SstvReceiver();
        foreach (var f in frames.Where(f => f[12] == 2)) rx.Push(f, Now);
        var state = rx.Latest(Now)!;
        Assert.True(state.NeedsDescription);
        Assert.Equal(0u, state.Missing);
        var request = SstvRepairRequest.Parse(SstvRepairRequest.Encode(state, PictureRoute.Nearby, ""))!;
        var header = Assert.Single(new SstvRepairOffer(picture, PictureRoute.Nearby, "", Now)
            .Reserve(request, PictureRoute.Nearby, "", Now));
        Assert.Equal(1, header[12]);
        Assert.Equal(image.Bytes, rx.Push(header, Now)!.Image!.Bytes);
    }

    [Fact]
    public void MixedAndUnknownRoutesStaySilentAcrossRestart()
    {
        var frames = new SstvPicture(Picture(4096), "Station", false).ReserveBatch();
        var receiver = new SstvReceiver();
        var first = receiver.Push(frames[0], Now, 255)!;
        Assert.Equal(PictureRoute.Nearby, first.ReplyRoute);
        var mixed = receiver.Push(frames[0], Now, 3)!;
        Assert.True(mixed.MixedRoutes);
        Assert.Null(mixed.ReplyRoute);
        var other = new SstvReceiver();
        var again = other.Restore(receiver.Export(Now), Now.AddMinutes(2))!;
        Assert.True(again.MixedRoutes);
        var later = Now.AddMinutes(4);
        foreach (var route in new[] { PictureRoute.Regional, PictureRoute.Nearby })
            Assert.Null(other.ReserveRequest(first.Id, route, "ykf", TimeSpan.FromSeconds(5), later));

        // Old archives did not preserve the origin. Require live evidence.
        var legacy = new SstvReceiver();
        var old = legacy.Restore([new SstvPartial(Now, [frames[0]])], later)!;
        Assert.Null(old.ReplyRoute);
        Assert.Null(legacy.ReserveRequest(first.Id, PictureRoute.Regional, "ykf", TimeSpan.FromSeconds(5), later));
        Assert.Equal(PictureRoute.Nearby, legacy.Push(frames[0], later, 255)!.ReplyRoute);
    }

    [Fact]
    public void InterleavedReceiptsDoNotBypassQuietPeriodOrThePerPictureBudget()
    {
        var a = new SstvPicture(Picture(4096), "A", false).ReserveBatch();
        var b = new SstvPicture(Picture(4096), "B", true).ReserveBatch();
        var rx = new SstvReceiver();
        var gap = TimeSpan.FromSeconds(8);
        var first = rx.Push(a[0], Now, 2)!;
        var second = rx.Push(b[0], Now, 3)!;
        byte[]? Ask(string id, int seconds) => rx.ReserveRequest(id, PictureRoute.Regional, "#ykf", gap, Now.AddSeconds(seconds));
        Assert.Null(Ask(first.Id, 23));
        Assert.NotNull(Ask(first.Id, 24));
        Assert.Null(Ask(second.Id, 30));
        Assert.Null(Ask(first.Id, 53));
        Assert.NotNull(Ask(second.Id, 54));
        Assert.Null(Ask(first.Id, 62));
        var archived = rx.Export(Now.AddSeconds(63));
        rx = new SstvReceiver();
        rx.Restore(archived, Now.AddSeconds(64));
        Assert.Null(Ask(first.Id, 83));
        Assert.NotNull(Ask(first.Id, 84));
        Assert.NotNull(Ask(first.Id, 114));
        Assert.NotNull(Ask(first.Id, 144));
        Assert.Null(Ask(first.Id, 180));
        Assert.NotNull(Ask(second.Id, 180));
        Assert.Null(Ask(second.Id, 1200));
    }

    [Fact]
    public void ARepairArrivingAfterTheFooterStartsANewQuietPeriod()
    {
        var frames = new SstvPicture(Picture(4096), "A", false).ReserveBatch();
        var rx = new SstvReceiver();
        var gap = TimeSpan.FromSeconds(7);
        var last = rx.Push(frames[^1], Now, 3)!;
        Assert.Equal(TimeSpan.Zero, rx.RequestWait(last, Now, gap));
        Assert.NotNull(rx.ReserveRequest(last.Id, PictureRoute.Regional, "#ykf", gap, Now));
        var partial = rx.Push(frames[2], Now.AddSeconds(27), 1)!;
        Assert.False(partial.EndSeen);
        Assert.False(partial.MixedRoutes);
        Assert.Null(rx.ReserveRequest(last.Id, PictureRoute.Regional, "#ykf", gap, Now.AddSeconds(44)));
        Assert.NotNull(rx.ReserveRequest(last.Id, PictureRoute.Regional, "#ykf", gap, Now.AddSeconds(48)));
    }

    [Fact]
    public async Task OptedInSenderAutomaticallyAnswersOnlyOnceOnTheApprovedRoute()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var session = app.Session!;
        await app.Pictures.JoinAsync(session, default);
        var slot = app.Pictures.CurrentChannel()!.Index;
        var wire = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        session.FrameTraced += (tx, frame) => { if (tx && frame[0] is 54 or 62) wire.Enqueue(frame); };
        var image = Picture(90);
        var transfer = new SstvPicture(image, "Maple", false);
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        Assert.Null(app.Pictures.RepairStatus());
        await app.Pictures.SendAsync(session, transfer, "#ykf", app.Pictures.Interval, new Progress<int>(), stop.Token, autoRepair: true);
        Assert.Equal(4, app.Pictures.RepairStatus()!.Remaining);
        Assert.Equal(12, wire.Count);
        var other = new SstvReceiver();
        var partial = other.Push(wire.ToArray()[1][5..], Now)!;
        var req = SstvRepairRequest.Encode(partial, PictureRoute.Regional, "ykf");
        app.Pictures.Receive(session, new(slot, 3, SstvWire.DataType,
            SstvRepairRequest.Encode(partial, PictureRoute.Regional, "yyz"), 0));
        Assert.False(app.Pictures.RepairStatus()!.Sending);
        for (int i = 0; i < 5; i++) app.Pictures.Receive(session, new(slot, 3, SstvWire.DataType, req, 1));
        while (app.Pictures.RepairStatus()?.Sending == true) await Task.Delay(25, stop.Token);
        Assert.Equal(15, wire.Count);
        Assert.Equal(1, app.Pictures.RepairStatus()!.Sent);
        Assert.Equal(3, app.Pictures.RepairStatus()!.Remaining);
        var result = wire.ToArray();
        Assert.Equal(result[0], result[12]);
        Assert.Equal(result[4], result[13]);
        Assert.Equal(new byte[] {54, 0}, result[14]);
        Assert.Equal(image.Bytes, other.Push(result[13][5..], Now)!.Image!.Bytes);
        app.Pictures.StopRepairs();
        app.Pictures.Receive(session, new(slot, 3, SstvWire.DataType, req, 1));
        Assert.Null(app.Pictures.RepairStatus());
        Assert.Equal(15, wire.Count);
    }

    [Fact]
    public async Task ExplicitRequestUsesOriginalChannelAndScopeNeverRepliesToOtherTraffic()
    {
        await using var fixture = new AppFixture();
        await fixture.ConnectAsync();
        var app = fixture.App;
        var session = app.Session!;
        await app.Pictures.JoinAsync(session, default);
        byte slot = app.Pictures.CurrentChannel()!.Index;
        var picture = new SstvPicture(Picture(4096), "Maple", false);
        var footer = picture.ReserveBatch()[^1];
        var wire = new List<byte[]>();
        session.FrameTraced += (tx, frame) => { if (tx && frame[0] is 54 or 62) wire.Add(frame); };
        app.Pictures.Receive(session, new(slot, 3, SstvWire.DataType, footer, 2));
        Assert.Empty(wire);
        Assert.Equal(1, await app.Pictures.RequestMissingAsync(session, picture.Id, slot, PictureRoute.Regional, "YKF", default));
        Assert.Equal(3, wire.Count);
        Assert.Equal(new byte[] {54, 0}.Concat(SHA256.HashData("#ykf"u8).Take(16)), wire[0]);
        Assert.Equal(new byte[] {62, slot, 255, 252, 255}, wire[1][..5]);
        Assert.Equal(new byte[] {54, 0}, wire[2]);
        var request = wire[1][5..];
        Assert.Equal(32, SstvRepairRequest.Parse(request)!.Needed);
        int requests = 0;
        app.Pictures.RepairRequested += (_, _, _) => requests++;
        app.Pictures.Receive(session, new(slot, 255, SstvWire.DataType, request, 2));
        app.Pictures.Receive(session, new((byte)(slot+1), 2, SstvWire.DataType, request, 2));
        Assert.Equal(0, requests);
        app.Pictures.Receive(session, new(slot, 2, SstvWire.DataType, request, 2));
        Assert.Equal(1, requests);
        Assert.Equal(3, wire.Count);
    }
}
