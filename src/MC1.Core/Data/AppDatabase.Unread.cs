using Dapper;
using MC1.Core.Models;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    public int CountUnread(string radio)
    {
        using var db = Open();
        return db.ExecuteScalar<int>("""
            SELECT (SELECT coalesce(sum(UnreadCount),0) FROM Contacts
                       WHERE RadioId=@radio AND coalesce(IsBlocked,0)=0 AND coalesce(NotificationLevel,0)<>@muted)
                 + (SELECT coalesce(sum(UnreadCount),0) FROM Channels
                       WHERE RadioId=@radio AND coalesce(NotificationLevel,0)<>@muted)
                 + (SELECT coalesce(sum(UnreadCount),0) FROM RemoteSessions
                       WHERE RadioId=@radio AND IsRoom=1 AND coalesce(NotificationLevel,0)<>@muted)
            """, new { radio, muted = (int)NotificationLevel.Muted });
    }

    // Take the snapshot and update it under one write lock. Incoming packets after commit
    // remain unread. Report each actual change for the per-thread notification dismissals.
    internal string[] ReadAllConversations(string radio)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        var args = new { radio };
        var keys = db.Query<string>("""
            SELECT 'dm:' || Id FROM Contacts WHERE RadioId=@radio AND coalesce(IsBlocked,0)=0
                AND (UnreadCount>0 OR UnreadMentions>0)
            UNION ALL SELECT 'ch:' || Idx FROM Channels WHERE RadioId=@radio AND (UnreadCount>0 OR UnreadMentions>0)
            UNION ALL SELECT 'room:' || Id FROM RemoteSessions WHERE RadioId=@radio AND IsRoom=1 AND UnreadCount>0
            """, args, tx).ToArray();
        if (keys.Length != 0)
            db.Execute("""
                UPDATE Messages SET IsRead=1, MentionSeen=1 WHERE RadioId=@radio AND IsRead=0
                    AND ContactId IN (SELECT Id FROM Contacts WHERE RadioId=@radio AND coalesce(IsBlocked,0)=0
                                      AND (UnreadCount>0 OR UnreadMentions>0));
                UPDATE Messages SET IsRead=1, MentionSeen=1 WHERE RadioId=@radio AND IsRead=0
                    AND ChannelIndex IN (SELECT Idx FROM Channels WHERE RadioId=@radio
                                         AND (UnreadCount>0 OR UnreadMentions>0));
                UPDATE Contacts SET UnreadCount=0, UnreadMentions=0 WHERE RadioId=@radio
                    AND coalesce(IsBlocked,0)=0 AND (UnreadCount>0 OR UnreadMentions>0);
                UPDATE Channels SET UnreadCount=0, UnreadMentions=0 WHERE RadioId=@radio
                    AND (UnreadCount>0 OR UnreadMentions>0);
                UPDATE RemoteSessions SET UnreadCount=0 WHERE RadioId=@radio AND IsRoom=1 AND UnreadCount>0;
                """, args, tx);
        tx.Commit();
        return keys;
    }
}
