using Dapper;
using MC1.Core.Models;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    // Exclude payloads, decoded text, private keys and sender names from the map.
    public IReadOnlyList<RxLogRecord> GetCartoReceptions(string radioId, long since, long through)
    {
        using var connection = Open();
        return connection.Query<RxLogRecord>("""
            SELECT Id, RadioId, ReceivedAt, RouteType, PathLength, PathNodes, PayloadType, ChannelName, PacketHash
            FROM RxLog WHERE RadioId=@radioId AND ReceivedAt BETWEEN @since AND @through
            ORDER BY ReceivedAt DESC, rowid DESC LIMIT 12000
            """, new { radioId, since, through }).AsList();
    }
}
