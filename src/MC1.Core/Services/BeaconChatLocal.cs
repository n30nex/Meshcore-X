using System.Security.Cryptography;
using MC1.Core.Models;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Core.Services;

public sealed record BeaconChatReception(
    DateTimeOffset ReceivedAt, IReadOnlyList<string> Hops, double? Snr, int? Rssi);

/// <summary>Local evidence for one Public or hashtag packet. No sender, text or key leaves the matcher.</summary>
public sealed record BeaconChatLocal(
    string PacketHash, IReadOnlyList<BeaconChatReception> Receptions, byte ChannelHash)
{
    public static bool IsPublic(ChannelRecord? channel) => channel?.IsPublic == true;

    // A private channel can have a hashtag for a display name. Only allow the
    // standard name-derived key used when joining a hashtag in the app.
    public static bool IsEligible(ChannelRecord? channel) =>
        IsPublic(channel) || (channel is { IsHashtag: true } &&
            HashtagUtilities.IsValidHashtagName(channel.Name[1..]) &&
            channel.Secret.AsSpan().SequenceEqual(HashtagUtilities.HashtagChannel(channel.Name).Secret));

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

    // Chat matching needs timestamps and counts for every repeat. Keep the small wire
    // path until a route is inspected, without retaining the RX row or its payload.
    private sealed class PackedHops : IReadOnlyList<string>
    {
        private readonly byte[] _bytes;
        private readonly int _width;
        private IReadOnlyList<string>? _items;

        public PackedHops(byte[] bytes, int width)
        {
            _bytes = (byte[])bytes.Clone();
            _width = width;
        }

        public int Count => _bytes.Length / _width;
        private IReadOnlyList<string> Items
        {
            get
            {
                if (Volatile.Read(ref _items) is { } cached) return cached;
                var hops = PathEncoding.HopHexes(_bytes, _width);
                return Interlocked.CompareExchange(ref _items, hops, null) ?? hops;
            }
        }

        public string this[int index] => Items[index];
        public IEnumerator<string> GetEnumerator() => Items.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Packet? ReadPacket(byte[] payload, byte[] secret, byte channelHash)
    {
        // A channel slot can be reused and the one-byte channel hash can collide.
        // Authenticate the full packet with the current channel's verified key.
        if (payload.Length < 1 + ChannelCrypto.MacSize + 16 || payload[0] != channelHash ||
            ChannelCrypto.Decrypt(payload[1..], secret) is not ChannelCrypto.DecryptResult.Success decoded)
            return null;

        var (sender, text) = ChannelMessageFormat.Parse(decoded.Text);
        var key = new MessageKey(decoded.Timestamp, decoded.TxtType, sender, text);
        byte[] input = [(byte)PayloadType.GroupText, .. payload];
        var hash = Convert.ToHexString(SHA256.HashData(input), 0, 8);
        return new Packet(key, hash);
    }

    internal static void MatchBatch(byte[] secret, IEnumerable<MessageRecord> messages, IEnumerable<RxLogRecord> rows,
        Func<IEnumerable<MessageRepeatRecord>> readLinks, Dictionary<string, BeaconChatLocal> result, CancellationToken ct)
    {
        var channelHash = ChannelCrypto.ChannelHash(secret);
        var decoded = new Dictionary<byte[], Packet?>(PayloadComparer);
        var packets = new Dictionary<MessageKey, List<Candidate>>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.PathLength is < 0 or > byte.MaxValue ||
                PathEncoding.Decode((byte)row.PathLength) is not { } path || path.ByteLength != row.PathNodes.Length)
                continue;
            if (!decoded.TryGetValue(row.PacketPayload, out var packet))
                decoded[row.PacketPayload] = packet = ReadPacket(row.PacketPayload, secret, channelHash);
            // Path, sender time and signal are per reception, even on a cache hit.
            if (packet is null || packet.Key.Timestamp != row.SenderTimestamp) continue;
            if (!packets.TryGetValue(packet.Key, out var matches))
                packets.Add(packet.Key, matches = []);
            matches.Add(new Candidate(row.Id, packet.Hash, new BeaconChatReception(Time.FromMs(row.ReceivedAt),
                row.PathNodes.Length == 0 ? Array.Empty<string>() : new PackedHops(row.PathNodes, path.HashSize),
                row.Snr, row.Rssi)));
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
            var receptions = new BeaconChatReception[matches.Count];
            for (var i = 0; i < receptions.Length; i++) receptions[i] = matches[i].Reception;
            result[message.Id] = new BeaconChatLocal(hash, receptions, channelHash);
        }
    }
}
