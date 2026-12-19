using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class HomeActivityTests
{
    [Fact]
    public async Task TotalsCountMessagesPerRadioAndOnlySuccessfulTransmissions()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        var window = new ActivityWindow(1001, 3000);
        db.SaveMessage(new() { RadioId = "a", SortDate = 1000 });
        db.SaveMessage(new() { RadioId = "a", SortDate = 1001 });
        db.SaveMessage(new() { RadioId = "a", SortDate = 3000 });
        db.SaveMessage(new() { RadioId = "b", SortDate = 1001 });
        foreach (var status in Enum.GetValues<MessageStatus>())
            db.SaveMessage(new() { RadioId = "a", Direction = 1, Status = (int)status, SortDate = 2500, SendCount = 2 });
        Assert.Equal((1L, 2L), db.GetMessageActivity("a", window));

        db.UpsertRemoteSession(new() { Id = "room", RadioId = "a", IsRoom = true, PublicKey = new byte[32] });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 1 });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 2 });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 2, IsFromSelf = true });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 3 });
        Assert.Equal((2L, 3L), db.GetMessageActivity("a", window));
        Assert.Equal((1L, 0L), db.GetMessageActivity("b", window));
    }

    [Fact]
    public async Task RecentPathsAreRadioScopedFloodMetadataAndStationsIdentifyRepeaters()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        db.UpsertContact(new() { RadioId = "a", PublicKey = [42, .. new byte[31]], Type = (int)ContactType.Repeater });
        void Add(long when, RouteType type = RouteType.Flood, string radio = "a") =>
            db.SaveRxLog(new()
            {
                RadioId = radio, ReceivedAt = when, RouteType = (int)type, PathLength = 1,
                PathNodes = [42], PacketPayload = [1, 2, 3]
            });
        Add(1);
        Add(2);
        Add(3, RouteType.Direct);
        Add(4, RouteType.TcFlood);
        Add(4, radio: "b");
        Add(5);
        var window = new ActivityWindow(2, 5);
        var routes = db.GetRecentFloodPaths("a", window);
        Assert.Equal(new long[] { 4, 2 }, routes.Select(r => r.ReceivedAt));
        Assert.All(routes, r => Assert.True(r.PacketPayload is null or { Length: 0 }));
        var report = MapActivity.Read(db, "a", window, includeLinks: false);
        Assert.True(Assert.Single(report.Rows).Station.IsRepeater);
        Assert.Empty(report.Links);
    }
}
