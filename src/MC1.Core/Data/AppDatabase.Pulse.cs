using Dapper;
using MC1.Core.Services;

namespace MC1.Core.Data;

// Both buckets have identical durations and half-open boundaries. A partially
// retained prior bucket is never used as evidence of an unusual change.
public readonly record struct NetworkPulse(int Packets, int Previous, int Active, int NewNodes, bool HasBaseline)
{
    public const long WindowMs = 15 * 60_000;
    public string Trend => !HasBaseline ? L.T("Collecting a baseline") :
        Packets >= 20 && Packets >= 3L * Math.Max(1, Previous) ? L.T("Traffic surge") :
        Previous >= 20 && 3L * Packets <= Previous ? L.T("Traffic slowed") :
        Packets == Previous ? L.T("Steady") : L.F("{0:+#,0;-#,0} packets", Packets - Previous);
}

public sealed partial class AppDatabase
{
    public NetworkPulse ReadPulse(string radio, MapActivityReport report)
    {
        var end = report.A.Window.EndMs;
        var start = end - NetworkPulse.WindowMs;
        var prior = start - NetworkPulse.WindowMs;
        using var db = Open();
        var counts = db.QuerySingle<(int Current,int Previous,int Discovered,bool History)>("""
            SELECT
                (SELECT count(*) FROM RxLog WHERE RadioId=@radio AND ReceivedAt>=@start AND ReceivedAt<@end),
                (SELECT count(*) FROM RxLog WHERE RadioId=@radio AND ReceivedAt>=@prior AND ReceivedAt<@start),
                (SELECT count(DISTINCT d.PublicKey) FROM DiscoveredNodes d
                 WHERE d.RadioId=@radio AND d.FirstSeen>=@start AND d.FirstSeen<@end
                 AND NOT EXISTS(SELECT 1 FROM Contacts c WHERE c.RadioId=@radio AND
                      c.PublicKey=d.PublicKey AND c.IsBlocked=1)),
                EXISTS(SELECT 1 FROM RxLog WHERE RadioId=@radio AND ReceivedAt<=@prior)
            """, new { radio, start, prior, end });
        int active = report.Rows.Count(r => r.A is { } a && a.LastMs >= start && a.LastMs < end);
        return new(counts.Current, counts.Previous, active, counts.Discovered, counts.History);
    }
}
