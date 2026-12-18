using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    /// <summary>Count messages once, excluding retries and failed or unsent transmissions.
    /// Room timestamps are in seconds. Normal chats use their corrected millisecond sort date.</summary>
    public (long Rx, long Tx) GetMessageActivity(string radioId, ActivityWindow window)
    {
        using var c = Open();
        return c.QuerySingle<(long, long)>("""
            SELECT count(*) FILTER (WHERE outgoing = 0),
                   count(*) FILTER (WHERE outgoing = 1 AND Status IN (@sent, @delivered))
            FROM (
                SELECT Direction AS outgoing, Status
                FROM Messages
                WHERE RadioId = @radioId AND SortDate >= @start AND SortDate < @end
                UNION ALL
                SELECT m.IsFromSelf, m.Status
                FROM RemoteSessions s JOIN RoomMessages m ON m.SessionId = s.Id
                WHERE s.RadioId = @radioId AND m.Timestamp >= @roomStart AND m.Timestamp < @roomEnd
            )
            """, new
        {
            radioId, start = window.StartMs, end = window.EndMs,
            roomStart = (window.StartMs + 999) / 1000, roomEnd = (window.EndMs + 999) / 1000,
            sent = (int)MessageStatus.Sent, delivered = (int)MessageStatus.Delivered
        });
    }

    // No packet payloads or message bodies are needed to draw the recent route list.
    public IReadOnlyList<RxLogRecord> GetRecentFloodPaths(string radioId, ActivityWindow window)
    {
        using var c = Open();
        return c.Query<RxLogRecord>("""
            SELECT ReceivedAt, RouteType, PathLength, PathNodes
            FROM RxLog
            WHERE RadioId = @radioId AND ReceivedAt >= @start AND ReceivedAt < @end
              AND RouteType IN (@flood, @tcFlood) AND PathLength BETWEEN 1 AND 255
              AND length(PathNodes) BETWEEN 1 AND @maxLength
            ORDER BY ReceivedAt DESC, rowid DESC LIMIT 256
            """, new
        {
            radioId, start = window.StartMs, end = window.EndMs,
            flood = (int)RouteType.Flood, tcFlood = (int)RouteType.TcFlood, maxLength = PathEncoding.MaxPathBytes
        }).AsList();
    }
}
