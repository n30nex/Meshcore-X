using System.Security.Cryptography;
using MC1.Core.Models;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Core.Services;

public sealed record BeaconChatReception(
    DateTimeOffset ReceivedAt, IReadOnlyList<string> Hops, double? Snr, int? Rssi);

/// <summary>Local evidence for one Public group packet. No sender or message content leaves the matcher.</summary>
public sealed record BeaconChatLocal(
    string PacketHash, IReadOnlyList<BeaconChatReception> Receptions, byte ChannelHash)
{
    private static readonly byte PublicHash = ChannelCrypto.ChannelHash(ChannelSecrets.PublicChannelSecret);

    public static bool IsPublic(ChannelRecord? channel) => channel?.IsPublic == true;

    private readonly record struct MessageKey(uint Timestamp, int TextType, string? Sender, string Text);
    private sealed record Candidate(MessageKey Key, string RxId, string Hash, BeaconChatReception Reception);

    private static Candidate? ReadPacket(RxLogRecord row)
    {
        // A channel slot can be reused and the one-byte channel hash can collide.
        // Require the actual packet to authenticate and decode with the well-known Public key.
        var payload = row.PacketPayload;
        if (payload.Length < 1 + ChannelCrypto.MacSize + 16 || payload[0] != PublicHash ||
            row.PathLength is < 0 or > byte.MaxValue ||
            PathEncoding.Decode((byte)row.PathLength) is not { } path || path.ByteLength != row.PathNodes.Length ||
            ChannelCrypto.Decrypt(payload[1..], ChannelSecrets.PublicChannelSecret) is not ChannelCrypto.DecryptResult.Success decoded ||
            decoded.Timestamp != row.SenderTimestamp)
            return null;

        var (sender, text) = ChannelMessageFormat.Parse(decoded.Text);
        var key = new MessageKey(decoded.Timestamp, decoded.TxtType, sender, text);
        byte[] input = [(byte)PayloadType.GroupText, .. payload];
        var hash = Convert.ToHexString(SHA256.HashData(input), 0, 8);
        var reception = new BeaconChatReception(Time.FromMs(row.ReceivedAt),
            PathEncoding.HopHexes(row.PathNodes, path.HashSize), row.Snr, row.Rssi);
        return new Candidate(key, row.Id, hash, reception);
    }

    internal static void MatchBatch(IEnumerable<MessageRecord> messages, IEnumerable<RxLogRecord> rows,
        IEnumerable<MessageRepeatRecord> repeats, Dictionary<string, BeaconChatLocal> result)
    {
        var packets = rows.Select(ReadPacket).OfType<Candidate>().ToLookup(p => p.Key);
        var links = repeats.ToLookup(r => r.MessageId, r => r.RxLogEntryId);
        foreach (var message in messages)
        {
            var key = new MessageKey(message.WireTimestamp, message.TextType, message.SenderName, message.Text);
            var groups = packets[key].GroupBy(p => p.Hash).ToArray();
            if (groups.Length > 1)
            {
                // Only explicit, verified repeat links can distinguish otherwise identical messages.
                var ids = links[message.Id].ToHashSet();
                groups = groups.Where(g => g.Any(p => ids.Contains(p.RxId))).ToArray();
            }
            if (groups.Length != 1) continue;
            result[message.Id] = new BeaconChatLocal(groups[0].Key,
                groups[0].Select(p => p.Reception).ToArray(), PublicHash);
        }
    }
}
