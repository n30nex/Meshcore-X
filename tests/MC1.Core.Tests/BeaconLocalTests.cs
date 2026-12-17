using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class BeaconLocalTests
{
    private static readonly DateTimeOffset Since = DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_123);

    private static RxLogRecord Advert(int offsetMs = 0, int size = 101) => new()
    {
        RadioId = "local",
        ReceivedAt = Since.ToUnixTimeMilliseconds() + offsetMs,
        PayloadType = (int)PayloadType.Advert,
        PacketPayload = Enumerable.Range(0, size).Select(i => (byte)i).ToArray(),
        PacketHash = "local-hash"
    };

    // Independent SHA-256 vectors for 04 followed by bytes 00 through size - 1.
    [Theory]
    [InlineData(101, "372649A1996B1FC1")]
    [InlineData(104, "10028882DCFA8101")]
    public void BeaconHashUsesAdvertTypeAndEntirePayload(int size, string hash)
    {
        var row = Advert(size: size);
        Assert.Equal(hash, BeaconLocalAdvert.FromRxLog(row)!.PacketHash);
        Assert.Equal("local-hash", row.PacketHash);
    }

    [Fact]
    public async Task MatchesFullKeyRadioTypeAndInclusiveTimeBeforeLimiting()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var local = Advert();
        var key = local.PacketPayload[..32];
        db.SaveRxLog(Advert(-1));
        db.SaveRxLog(local);
        var otherNode = Advert(1);
        otherNode.PacketPayload[31] ^= 1;
        db.SaveRxLog(otherNode);
        var otherRadio = Advert(2);
        otherRadio.RadioId = "other";
        db.SaveRxLog(otherRadio);
        var otherType = Advert(3);
        otherType.PayloadType = (int)PayloadType.GroupText;
        db.SaveRxLog(otherType);

        var match = Assert.Single(db.GetBeaconLocalAdverts("local", key, Since));
        Assert.Equal(Since, match.ReceivedAt);
        Assert.Equal(Since, Assert.Single(db.GetBeaconLocalAdverts("local", key, Since, limit: 1)).ReceivedAt);
        Assert.Empty(db.GetBeaconLocalAdverts("local", key[..31], Since));
        Assert.Empty(db.GetBeaconLocalAdverts("local", local.PacketPayload[..33], Since));
    }

    [Fact]
    public async Task SameAdvertKeepsDirectAndRepeatedReceptionsWithTheirOwnPathsAndSignal()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var direct = Advert();
        var key = direct.PacketPayload[..32];
        db.SaveRxLog(direct);
        for (var width = 1; width <= 3; width++)
        {
            var repeat = Advert(width);
            repeat.PathLength = PathEncoding.Encode(width, 2);
            repeat.PathNodes = Convert.FromHexString("01ABCD00EF23")[..(width * 2)];
            repeat.Snr = -width - 0.25;
            repeat.Rssi = -90 - width;
            db.SaveRxLog(repeat);
        }

        var rows = db.GetBeaconLocalAdverts("local", key, Since);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Equal("372649A1996B1FC1", row.PacketHash));
        Assert.Equal(new[] { "01ABCD", "00EF23" }, rows[0].Hops);
        Assert.Equal(new[] { "01AB", "CD00" }, rows[1].Hops);
        Assert.Equal(new[] { "01", "AB" }, rows[2].Hops);
        Assert.Empty(rows[3].Hops);
        Assert.Null(rows[3].Rssi);
        Assert.Null(rows[3].Snr);
        Assert.Equal(-3.25, rows[0].Snr);
        Assert.Equal(-93, rows[0].Rssi);
        Assert.Equal(Since.AddMilliseconds(3), Assert.Single(db.GetBeaconLocalAdverts("local", key, Since, 1)).ReceivedAt);
        Assert.All(db.GetRxLog("local"), row => Assert.Equal("local-hash", row.PacketHash));
    }

    [Theory]
    [InlineData(0xC0)]
    [InlineData(0x82)]
    [InlineData(0x100)]
    public void MalformedPathsAreNotCountedAsDirect(int encoded)
    {
        var row = Advert();
        row.PathLength = encoded;
        Assert.Null(BeaconLocalAdvert.FromRxLog(row));
    }
}
