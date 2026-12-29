using Dapper;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    // One scoped, streaming read for all repeaters. Never hydrate telemetry or neighbour JSON.
    internal sealed class HealthPoint
    {
        public string StationKey { get; set; } = "";
        public long CapturedAt { get; set; }
        public long? BatteryMv { get; set; }
        public long? Uptime { get; set; }
    }

    internal IEnumerable<HealthPoint> NetworkHealth(string radio, long start, long end)
    {
        using var c = Open();
        foreach (var row in c.Query<HealthPoint>("""
            SELECT hex(PublicKey) AS StationKey, CapturedAt, BatteryMv, Uptime
            FROM NodeSnapshots WHERE RadioId=@radio AND length(PublicKey)=32
            AND CapturedAt>=@start AND CapturedAt<@end AND (BatteryMv>0 OR Uptime>=0)
            ORDER BY CapturedAt, Id
            """, new { radio, start, end }, buffered: false))
            yield return row;
    }
}
