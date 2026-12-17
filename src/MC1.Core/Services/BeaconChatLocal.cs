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
    private sealed record Packet(MessageKey Key, string Hash);
    private readonly record struct Candidate(string RxId, string Hash, BeaconChatReception Reception);

    // Deduplicate only byte-for-byte identical ciphertext within this scan. A
    // truncated packet hash or an RX log label is not evidence of identity.
    private static readonly IEqualityComparer<byte[]> PayloadComparer = EqualityComparer<byte[]>.Create(
        (a, b) => a.AsSpan().SequenceEqual(b), bytes =>
        {
            var hash = new HashCode();
            hash.AddBytes(bytes);
            return hash.ToHashCode();
        });

    private static Packet? ReadPacket(byte[] payload)
    {
        // A channel slot can be reused and the one-byte channel hash can collide.
        // Require the actual packet to authenticate and decode with the well-known Public key.
        if (payload.Length < 1 + ChannelCrypto.MacSize + 16 || payload[0] != PublicHash ||
            ChannelCrypto.Decrypt(payload[1..], ChannelSecrets.PublicChannelSecret) is not ChannelCrypto.DecryptResult.Success decoded)
            return null;

        var (sender, text) = ChannelMessageFormat.Parse(decoded.Text);
        var key = new MessageKey(decoded.Timestamp, decoded.TxtType, sender, text);
        byte[] input = [(byte)PayloadType.GroupText, .. payload];
        var hash = Convert.ToHexString(SHA256.HashData(input), 0, 8);
        return new Packet(key, hash);
    }

    internal static void MatchBatch(IEnumerable<MessageRecord> messages, IEnumerable<RxLogRecord> rows,
        Func<IEnumerable<MessageRepeatRecord>> readLinks, Dictionary<string, BeaconChatLocal> result, CancellationToken ct)
    {
        var decoded = new Dictionary<byte[], Packet?>(PayloadComparer);
        var packets = new Dictionary<MessageKey, List<Candidate>>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.PathLength is < 0 or > byte.MaxValue ||
                PathEncoding.Decode((byte)row.PathLength) is not { } path || path.ByteLength != row.PathNodes.Length)
                continue;
            if (!decoded.TryGetValue(row.PacketPayload, out var packet))
                decoded[row.PacketPayload] = packet = ReadPacket(row.PacketPayload);
            // Path, sender time and signal are per reception, even on a cache hit.
            if (packet is null || packet.Key.Timestamp != row.SenderTimestamp) continue;
            if (!packets.TryGetValue(packet.Key, out var matches))
                packets.Add(packet.Key, matches = []);
            matches.Add(new Candidate(row.Id, packet.Hash, new BeaconChatReception(Time.FromMs(row.ReceivedAt),
                PathEncoding.HopHexes(row.PathNodes, path.HashSize), row.Snr, row.Rssi)));
        }

        ILookup<string, string?>? links = null;
        foreach (var message in messages)
        {
            ct.ThrowIfCancellationRequested();
            var key = new MessageKey(message.WireTimestamp, message.TextType, message.SenderName, message.Text);
            if (!packets.TryGetValue(key, out var matches)) continue;
            var hash = matches[0].Hash;
            if (matches.Exists(p => p.Hash != hash))
            {
                // Only explicit, verified repeat links can distinguish otherwise identical messages.
                links ??= readLinks().ToLookup(r => r.MessageId, r => r.RxLogEntryId);
                var ids = links[message.Id].ToHashSet();
                var linked = matches.Where(p => ids.Contains(p.RxId)).Select(p => p.Hash).Distinct().Take(2).ToArray();
                if (linked.Length != 1) continue;
                hash = linked[0];
                matches = matches.FindAll(p => p.Hash == hash);
            }
            result[message.Id] = new BeaconChatLocal(hash, matches.Select(p => p.Reception).ToArray(), PublicHash);
        }
    }
}
