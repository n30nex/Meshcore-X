using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed record AwayActivity(int NewNodes, IReadOnlyList<ActivityStation> Returned);

public sealed partial class AppDatabase
{
    // Run only for a resume, on a worker. Require a previous positive identification
    // before counting a repeater as back. No message bodies or channel keys are read.
    public AwayActivity ReadAway(string radio, long since, long until)
    {
        if (since <= 0 || until <= since) return new(0, []);
        using var db = Open();
        var discovered = db.ExecuteScalar<int>("""
            SELECT COUNT(*) FROM DiscoveredNodes d
            WHERE d.RadioId = @radio AND d.FirstSeen > @since AND d.FirstSeen <= @until
              AND NOT EXISTS (SELECT 1 FROM Contacts c WHERE c.RadioId = d.RadioId
                  AND c.PublicKey = d.PublicKey AND c.IsBlocked = 1)
            """, new { radio, since, until });
        var rows = db.Query<RxLogRecord>("""
            SELECT RadioId, ReceivedAt, RouteType, PayloadType, PathLength, PathNodes,
                CASE WHEN PathLength = 0 THEN substr(PacketPayload,1,100) ELSE X'' END AS PacketPayload
            FROM RxLog WHERE RadioId = @radio AND ReceivedAt > @start AND ReceivedAt <= @until
                AND RouteType IN (@flood, @tcFlood) AND (PathLength > 0 OR
                  (PathLength = 0 AND PayloadType = @advert AND length(PacketPayload) >= 100))
            ORDER BY ReceivedAt DESC, rowid DESC LIMIT 5000
            """, new { radio, start = since - 86_400_000, until,
                flood = (int)RouteType.Flood, tcFlood = (int)RouteType.TcFlood, advert = (int)PayloadType.Advert },
            buffered: false);
        var newer = new Dictionary<string, long>();
        var returned = new Dictionary<string, ActivityStation>();
        RepeaterIndex? index = null;
        foreach (var row in rows)
        {
            if (row.ReceivedAt <= since && newer.Count == 0) break;
            index ??= RepeaterIndex.Load(this, radio);
            if (index.FinalHop(row) is not { } station) continue;
            if (newer.TryGetValue(station.Key, out var heard) && heard - row.ReceivedAt >= RepeaterSignal.QuietMs)
                returned.TryAdd(station.Key, station);
            if (row.ReceivedAt > since) newer[station.Key] = row.ReceivedAt;
            else newer.Remove(station.Key);
        }
        return new(discovered, returned.Values.ToArray());
    }
}
