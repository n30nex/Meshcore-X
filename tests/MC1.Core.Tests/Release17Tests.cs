using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public class Release17Tests
{
    [Fact]
    public void AlertSlotsAndPayloadUseExactLengths()
    {
        var slots = Assert.IsType<MeshEvent.DeviceRuleSlots>(PacketParser.Parse([0x65, 2, 1, 12, 0, 2, 0, 0]));
        Assert.Equal(new byte[] { 1, 2 }, slots.Ids);
        Assert.IsType<MeshEvent.ParseFailure>(PacketParser.Parse([0x65, 2, 1, 12, 0]));
        var blob = Assert.IsType<MeshEvent.DeviceRuleValue>(PacketParser.Parse([0x64, 1, 4, 0, 1, 1, 0, 0]));
        Assert.Equal((byte)1, blob.Id);
        Assert.Equal("All by default · Channels 0 · Contacts 0", RadioAlerts.Describe(blob.Data));
        Assert.IsType<MeshEvent.ParseFailure>(PacketParser.Parse([0x64, 1, 5, 0, 1, 1, 0, 0]));
        Assert.Throws<InvalidDataException>(() => RadioAlerts.Describe([2, 1, 0, 0]));
        Assert.Throws<InvalidDataException>(() => RadioAlerts.Describe([1, 1, 1, 0]));
        Assert.True(RadioAlerts.Compatible("Seeed Wio Tracker L1 Pro"));
        Assert.False(RadioAlerts.Compatible("Seeed T1000-E"));
    }

    [Fact]
    public void AlertEncodingNeverDropsRulesOrSendsAFullKey()
    {
        var key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var contact = new ContactRecord { PublicKey = key, IsBlocked = true };
        var channel = new ChannelRecord { Idx = 2, NotificationLevel = (int)NotificationLevel.MentionsOnly };
        var encoded = RadioAlerts.Encode([channel], [contact]);
        Assert.Equal(new byte[] {1,1,1,2,2,1,1,2,3,4,5,6,0}, encoded);
        Assert.Contains("Contacts 1", RadioAlerts.Describe(encoded));
        Assert.Throws<InvalidOperationException>(() => RadioAlerts.Encode(Enumerable.Repeat(channel,17), []));
        Assert.Throws<InvalidOperationException>(() => RadioAlerts.Encode([], [contact, new() { PublicKey = key }]));
    }

    [Theory]
    [InlineData(10, 22, 22, 13)]
    [InlineData(20, 21, 22, 21)]
    [InlineData(20, 30, 22, 22)]
    [InlineData(10, 8, 22, 10)]
    [InlineData(-9, 5, 22, -6)]
    public void RetryStepIsBounded(int current, int cap, int max, int result) =>
        Assert.Equal(result, RadioAlerts.NextPower(current, cap, max));

    [Fact]
    public void BadCoordinatePairsAreOmittedAndSlotsStayStable()
    {
        var contact = new NodeConfigFile.ContactConfig { PublicKey = new string('A',64), Latitude = "43.1", Longitude = "nan" };
        var frame = NodeConfigService.ToMeshContact(contact);
        Assert.Equal(0, frame.Latitude);
        Assert.Equal(0, frame.Longitude);
        var used = new HashSet<int> { 0, 1 };
        Assert.Equal(4, RestoreSlots.Choose(4, used, 6));
        Assert.Equal(2, RestoreSlots.Choose(1, used, 6));
        Assert.Equal(-1, RestoreSlots.Choose(null, used, 2));
    }

    [Fact]
    public async Task SnapshotProtectsChatsDraftsAndFavourites()
    {
        await using var f = new AppFixture();
        await f.ConnectAsync();
        var db = f.App.Db;
        var id = f.App.RadioId!;
        var keys = db.GetContacts(id).Select(c => c.PublicKey).ToList();
        var entries = Enumerable.Range(1, 5).Select(i => new ContactRecord
        {
            RadioId = id, PublicKey = Enumerable.Repeat((byte)(i+40),32).ToArray(), Name = "Test " + i
        }).ToArray();
        entries[0].Flags = (int)ContactFlags.Favorite;
        entries[1].DraftText = "draft";
        entries[2].IsPinned = true;
        entries[3].LastMessageAt = 4;
        foreach (var c in entries) db.UpsertContact(c);
        Assert.Equal(entries[4].Id, Assert.Single(db.PruneContacts(id, keys)));
    }
}
