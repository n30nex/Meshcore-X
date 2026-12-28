using System.Xml.Linq;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using Xunit;

namespace MC1.Core.Tests;

public sealed class Preview19Tests
{
    [Fact]
    public async Task EncryptedTransferRestoresAnOfflineCopyAndKeepsOtherRadios()
    {
        await using var f = new AppFixture();
        var db = f.App.Db;
        var bytes = Enumerable.Range(1,32).Select(i => (byte)i).ToArray();
        var r = Convert.ToHexString(bytes).ToLowerInvariant();
        db.UpsertRadio(new RadioRecord { Id = r, PublicKey = bytes, Name = "Test radio" });
        var ch = new ChannelRecord { RadioId = r, Name = "#demo", Idx = 1 };
        db.UpsertChannel(ch);
        var m = new MessageRecord { RadioId = r, ChannelIndex = 1, SenderName = "Pat", Text = "sample message", SortDate = 123, Status = 3 };
        db.SaveMessage(m);
        db.UpsertContact(new ContactRecord { RadioId = r, PublicKey = bytes, Name = "Test" });
        Assert.True(db.SetChatBookmark(r,"ch:1",ch.Id,m.Id,true));
        db.SaveQuickReplies(r,["On my way!"]);
        var pass = Guid.NewGuid().ToString();
        var file = ProfileTransfer.Write(db,r,new AppSettings { ChatFontSize = 16, BubbleSpacing = 2.5 },pass);
        Assert.False(file.AsSpan().IndexOf("sample message"u8) >= 0);
        var imported = ProfileTransfer.Read(file,pass);
        Assert.Equal(1,imported.Contacts);
        Assert.Equal(1,imported.Messages);
        var prefs = new AppSettings();
        imported.ApplyStyle(prefs);
        Assert.Equal(2.5,prefs.BubbleSpacing);
        var copy = new AppDatabase(Path.Combine(Path.GetDirectoryName(db.Path)!,"other.db"));
        copy.SaveQuickReplies("other",["Stay here"]);
        imported.Restore(copy,false);
        imported.Restore(copy,true);
        Assert.Equal(m.Text,copy.GetMessage(m.Id)?.Text);
        Assert.Equal(m.Id,Assert.Single(copy.ChatInbox(r,false)).Id);
        Assert.Equal("On my way!",Assert.Single(copy.GetQuickReplies(r)));
        Assert.Equal("Stay here",Assert.Single(copy.GetQuickReplies("other")));
        Assert.Throws<InvalidDataException>(()=>ProfileTransfer.Read(file,"wrong password"));
        file[^1] ^= 1;
        Assert.Throws<InvalidDataException>(()=>ProfileTransfer.Read(file,pass));
    }

    [Fact]
    public void BatteryEstimateWaitsForEvidenceAndResetsOnChargeOrSwitch()
    {
        var trend = new BatteryTrend();
        Assert.Empty(trend.Observe("r",80,0));
        Assert.Empty(trend.Observe("r",78,1800000));
        Assert.Contains("19 h",trend.Observe("r",76,3600000));
        Assert.Empty(trend.Observe("r",77,3900000));
        Assert.Empty(trend.Observe("s",60,9000000));
    }

    [Fact]
    public async Task CartoHistoryPreservesRouteTypeAndOmitsPayloads()
    {
        await using var fixture = new AppFixture();
        var db = fixture.App.Db;
        foreach (var route in Enum.GetValues<RouteType>())
        {
            var rx = new RxLogRecord
            {
                RadioId = "local", RouteType = (int)route, PathLength = 2, PathNodes = [1, 2],
                ReceivedAt = 40 + (int)route, PacketHash = "1234567812345678", RawPayload = [42], PacketPayload = [43], DecodedText = "test"
            };
            db.SaveRxLog(rx);
            var saved = Assert.Single(db.GetCartoReceptions(rx.RadioId, rx.ReceivedAt, rx.ReceivedAt));
            Assert.Equal(route, saved.Route);
            Assert.Equal(rx.PacketHash, saved.PacketHash);
            Assert.Equal(rx.PathNodes, saved.PathNodes);
            Assert.Empty(saved.RawPayload);
            Assert.Empty(saved.PacketPayload);
            Assert.Null(saved.DecodedText);
        }
    }

    [Fact]
    public void FieldExportsKeepCoordinatesAndEscapeUntrustedLabels()
    {
        var row = new SurveyReading(new(45,-75),new("id","=Test & <one>",45,-75),SurveyResult.Heard,123,-4.5);
        Assert.Contains("'=Test & <one>", FieldReport.Export([row],false));
        var gpx = XDocument.Parse(FieldReport.Export([row],true));
        Assert.Contains(row.Station.Name,gpx.Root!.Value);
        var unusual = row with { Station = row.Station with { Name = "É\u000Bté & <☀> 📡\uFFFF\uD800\tA" } };
        var clean = XDocument.Parse(FieldReport.Export([unusual],true));
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Assert.Equal("Été & <☀> 📡\tA", Assert.Single(clean.Descendants(ns+"name")).Value);
        Assert.Throws<InvalidDataException>(()=>FieldReport.Export([row with { Position = new(95,0) }],true));
    }
}
