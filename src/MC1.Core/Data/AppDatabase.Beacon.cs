using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    /// <summary>Local receptions of one node's adverts, newest first, including repeat paths.</summary>
    public IReadOnlyList<BeaconLocalAdvert> GetBeaconLocalAdverts(
        string radioId, byte[] publicKey, DateTimeOffset since, int limit = 50)
    {
        if (string.IsNullOrWhiteSpace(radioId) || publicKey is not { Length: 32 } || limit <= 0)
            return [];

        using var c = Open();
        var rows = c.Query<RxLogRecord>("""
            SELECT ReceivedAt, PacketPayload, PathLength, PathNodes, Snr, Rssi
            FROM RxLog
            WHERE RadioId = @radioId AND ReceivedAt >= @sinceMs
              AND PayloadType = @advert AND substr(PacketPayload, 1, 32) = @publicKey
              AND PathLength IS NOT NULL
            ORDER BY ReceivedAt DESC, rowid DESC
            LIMIT @limit
            """, new { radioId, sinceMs = Time.ToMs(since), advert = (int)PayloadType.Advert, publicKey, limit });

        return rows.Select(BeaconLocalAdvert.FromRxLog).OfType<BeaconLocalAdvert>().ToList();
    }
}
