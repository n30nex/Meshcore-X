using Dapper;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace MC1.Core.Tests;

public sealed class Preview112Tests
{
    private static string AddRadio(MeshApp app, byte seed)
    {
        byte[] key = [seed, .. new byte[31]];
        string id = Convert.ToHexString(key).ToLowerInvariant();
        app.Db.UpsertRadio(new RadioRecord { Id = id, PublicKey = key, Name = "Sample" });
        return id;
    }

    [Fact]
    public async Task ForgetAndRestoreCleansOnlyThatRadioAndRecoversOldOrphans()
    {
        await using var fixture = new AppFixture();
        var app = fixture.App;
        var first = AddRadio(app, 1);
        var other = AddRadio(app, 2);
        foreach (var id in new[]{ first, other })
        {
            app.Db.SaveQuickReplies(id, ["Local " + id]);
            app.Settings.Update(st =>
            {
                (st.RepeaterWatches ??= [])[id] = new(id, true);
                (st.LastForeground ??= [])[id] = 1;
                st.AppliedRadioPresets[id] = "preset";
                st.PreRepeatRadio[id] = "previous";
            });
        }
        app.Db.UpsertContact(new ContactRecord { RadioId = first, Name = "Québec 📡", PublicKey = new byte[32] });
        app.Db.SaveMessage(new MessageRecord { RadioId = first, ChannelIndex = 0, Text = "Réception", SortDate = 100, Status = 3 });
        var password = Guid.NewGuid().ToString();
        var preview = ProfileTransfer.Inspect(app.Db, first, app.Settings.Current);
        var bytes = ProfileTransfer.Write(app.Db, first, app.Settings.Current, password);
        Assert.True(preview.Fits);
        Assert.Equal(bytes.LongLength, preview.Bytes);
        Assert.Equal(1, preview.Contacts);
        Assert.Equal(1, preview.Messages);
        var file = ProfileTransfer.Read(bytes, password);
        app.ForgetRadio(first);
        var prefs = app.Settings.Current;
        Assert.DoesNotContain(first, prefs.RepeaterWatches!.Keys);
        Assert.DoesNotContain(first, prefs.LastForeground!.Keys);
        Assert.DoesNotContain(first, prefs.AppliedRadioPresets.Keys);
        Assert.DoesNotContain(first, prefs.PreRepeatRadio.Keys);
        Assert.Contains(other, prefs.RepeaterWatches.Keys);
        Assert.DoesNotContain("Local " + first, app.Db.GetQuickReplies(first));
        app.Db.SaveQuickReplies(first, ["1.11.3 orphan"]);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = app.Db.Path }.ToString());
        db.Open();
        db.Execute("ALTER TABLE Contacts ADD COLUMN Extra TEXT DEFAULT 'fallback'");
        db.Execute("CREATE TRIGGER fail_write BEFORE INSERT ON Messages BEGIN SELECT RAISE(ABORT,'test'); END;");
        Assert.Throws<SqliteException>(() => file.Restore(app.Db, false));
        Assert.Null(app.Db.GetRadio(first));
        Assert.Equal("1.11.3 orphan", Assert.Single(app.Db.GetQuickReplies(first)));
        Assert.Equal("Local " + other, Assert.Single(app.Db.GetQuickReplies(other)));
        db.Execute("DROP TRIGGER fail_write");
        file.Restore(app.Db, false);
        Assert.Equal("fallback", db.QuerySingle<string>("SELECT Extra FROM Contacts WHERE RadioId=@first",new{first}));
        Assert.Equal("Local " + first, Assert.Single(app.Db.GetQuickReplies(first)));
        Assert.Equal("Local " + other, Assert.Single(app.Db.GetQuickReplies(other)));
        app.Db.SaveQuickReplies(first, ["Keep this"]);
        Assert.Throws<SqliteException>(() => file.Restore(app.Db, false));
        Assert.Equal("Keep this", Assert.Single(app.Db.GetQuickReplies(first)));
    }

    [Fact]
    public async Task OversizeRxCanBeOmittedWithoutDeletingTheOriginal()
    {
        await using var fixture = new AppFixture();
        var app = fixture.App;
        var radio = AddRadio(app, 3);
        app.Db.SaveMessage(new MessageRecord { RadioId = radio, ChannelIndex = 0, Text = "Keep", SortDate = 42 });
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = app.Db.Path }.ToString());
        db.Open();
        // Binary payloads also incur base64 expansion in the portable format.
        db.Execute("""
            WITH RECURSIVE slots(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM slots WHERE i < 50)
            INSERT INTO RxLog(Id, RadioId, ReceivedAt, RawPayload)
            SELECT 'rx' || i, @radio, i, zeroblob(1048576) FROM slots;
            """, new { radio });
        Assert.False(ProfileTransfer.Inspect(app.Db, radio, app.Settings.Current).Fits);
        var smaller = ProfileTransfer.Inspect(app.Db, radio, app.Settings.Current, includeRx: false);
        Assert.True(smaller.Fits);
        var password = Guid.NewGuid().ToString();
        var transfer = ProfileTransfer.Write(app.Db, radio, app.Settings.Current, password, includeRx: false);
        Assert.Equal(smaller.Bytes, transfer.LongLength);
        var file = ProfileTransfer.Read(transfer, password);
        Assert.Equal(0, file.Rx);
        Assert.Equal(1, file.Messages);
        Assert.Equal(50, db.ExecuteScalar<int>("SELECT COUNT(*) FROM RxLog WHERE RadioId=@radio", new { radio }));
    }

    [Fact]
    public async Task ReadingAllBatchesTheBadgeButPreservesNotificationKeysAndOtherRadios()
    {
        await using var fixture = new AppFixture();
        var app = fixture.App;
        var one = AddRadio(app, 1);
        var two = AddRadio(app, 2);
        app.SetOfflineRadio(one);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = app.Db.Path }.ToString());
        db.Open();
        db.Execute("""
            INSERT INTO Contacts(Id, RadioId, PublicKey, Name, IsBlocked, UnreadCount)
            VALUES('direct',@one,randomblob(32),'Test',0,1),('blocked',@one,randomblob(32),'Hidden',1,8);
            INSERT INTO Channels(Id, RadioId, Idx, Name, Secret, UnreadCount, UnreadMentions, NotificationLevel)
            VALUES('public',@one,0,'Public',zeroblob(16),2,1,0),('muted',@one,2,'#ykf',randomblob(16),4,0,2),
                  ('other',@two,0,'Public',zeroblob(16),9,0,0);
            INSERT INTO RemoteSessions(Id, RadioId, PublicKey, IsRoom, UnreadCount, NotificationLevel)
            VALUES('room',@one,randomblob(32),1,3,1),('node',@one,randomblob(32),0,4,0);
            INSERT INTO Messages(Id,RadioId,ChannelIndex,Text,SortDate,IsRead,MentionSeen)
            VALUES('a',@one,0,'one',1,0,0),('b',@two,0,'two',1,0,0);
            """, new {one, two});
        Assert.Equal(6, app.Messages.TotalUnread());
        var dismissed = new List<string>();
        app.Messages.ConversationRead += dismissed.Add;
        app.Messages.MarkAllRead(two);
        Assert.Empty(dismissed);
        app.Messages.MarkAllRead(one);
        app.Messages.MarkAllRead(one);
        Assert.Equal(new[] { "ch:0", "ch:2", "dm:direct", "room:room" }, dismissed.Order());
        Assert.Equal(0, app.Messages.TotalUnread());
        Assert.Equal(9, app.Db.CountUnread(two));
        Assert.Equal(8, app.Db.GetContact("blocked")!.UnreadCount);
        Assert.Equal(4, app.Db.GetRemoteSession("node")!.UnreadCount);
        Assert.True(app.Db.GetMessage("a")!.IsRead);
        Assert.False(app.Db.GetMessage("b")!.IsRead);
    }
}
