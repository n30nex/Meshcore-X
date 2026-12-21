using Dapper;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    public (long First, long Last)? GetActivityRange(string radioId)
    {
        using var c = Open();
        const string sql = """
            SELECT ReceivedAt FROM RxLog WHERE RadioId = @radioId
            AND ReceivedAt BETWEEN 1 AND 253402214399999 ORDER BY ReceivedAt
            """;
        var last = c.QuerySingleOrDefault<long?>(sql + " DESC LIMIT 1", new { radioId });
        return last is null ? null : (c.QuerySingle<long>(sql + " LIMIT 1", new { radioId }), last.Value);
    }

    // Stream only metadata, plus the full sender key for valid-length adverts.
    // Text, messages and channel secrets never enter this analysis.
    internal IEnumerable<ActivityReception> ActivityReceptions(string radioId, ActivityWindow window, bool chronological = false)
    {
        using var c = Open();
        foreach (var row in c.Query<ActivityReception>("""
            SELECT ReceivedAt, Snr, Rssi, PacketHash, coalesce(PayloadType, -1) PayloadType,
                   coalesce(RouteType, -1) RouteType, coalesce(PathLength, -1) PathLength, PathNodes,
                   CASE WHEN PayloadType = @advert AND length(PacketPayload) >= 100
                        THEN hex(substr(PacketPayload, 1, 32)) END AdvertKey
            FROM RxLog
            WHERE RadioId = @radioId AND ReceivedAt >= @start AND ReceivedAt < @end
            """ + (chronological ? " ORDER BY ReceivedAt" : ""), new { radioId, start = window.StartMs, end = window.EndMs, advert = (int)PayloadType.Advert },
            buffered: false))
            yield return row;
    }
}
