using System.Security.Cryptography;
using MC1.Core.Models;
using MeshCore;

namespace MC1.Core.Services;

public sealed record BeaconLocalAdvert(
    DateTimeOffset ReceivedAt, string PacketHash, IReadOnlyList<string> Hops, double? Snr, int? Rssi)
{
    internal static BeaconLocalAdvert? FromRxLog(RxLogRecord row)
    {
        if (row.PathLength is < 0 or > byte.MaxValue ||
            PathEncoding.Decode((byte)row.PathLength) is not { } path ||
            row.PathNodes.Length != path.ByteLength)
            return null;

        // Beacon includes the payload type in its hash. The RX log's own hash omits it.
        byte[] input = [(byte)PayloadType.Advert, .. row.PacketPayload];
        var hash = Convert.ToHexString(SHA256.HashData(input), 0, 8);
        return new BeaconLocalAdvert(Time.FromMs(row.ReceivedAt), hash,
            PathEncoding.HopHexes(row.PathNodes, path.HashSize), row.Snr, row.Rssi);
    }
}
