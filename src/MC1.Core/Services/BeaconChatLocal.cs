using System.Security.Cryptography;
using MC1.Core.Models;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Core.Services;

public sealed record BeaconChatReception(
    DateTimeOffset ReceivedAt, IReadOnlyList<string> Hops, double? Snr, int? Rssi);

/// <summary>A Public or standard hashtag message retrieved from a companion queue without a recorded RF frame.
/// Candidates stay local. Only an exact, unambiguous result from Beacon's published index
/// can supply a packet ID for the detail request.</summary>
public sealed record BeaconQueuedMessage(string Hash, string WithSpaceHash, byte ChannelHash, DateTimeOffset SentAt)
{
    public bool Near(DateTimeOffset at) => Math.Abs((at - SentAt).TotalSeconds) <= 120;

    public BeaconChannelSummary? Match(IReadOnlyDictionary<string, BeaconChannelSummary> reports)
    {
        var found = reports.TryGetValue(Hash, out var normal);
        var padded = reports.TryGetValue(WithSpaceHash, out var spaced);
        if (found == padded) return null; // Neither, or two distinct packets with the same parsed text.
        var report = found ? normal : spaced;
        return report is { ObserverCount: > 0 } && Near(report.FirstHeard) &&
            report.PacketHash.Equals(found ? Hash : WithSpaceHash, StringComparison.OrdinalIgnoreCase) ? report : null;
    }

}

/// <summary>Local evidence for one Public or hashtag packet. No sender, text or key leaves the matcher.</summary>
public sealed record BeaconChatLocal(
    string PacketHash, IReadOnlyList<BeaconChatReception> Receptions, byte ChannelHash)
{
    public BeaconQueuedMessage? Queued { get; init; }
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
        return new Packet(key, GroupHash(payload));
    }

    internal static string GroupHash(byte[] payload)
    {
        byte[] input = [(byte)PayloadType.GroupText, .. payload];
        return Convert.ToHexString(SHA256.HashData(input), 0, 8);
    }

    // This projection never creates a log entry. Reading hundreds of captures
    // should not generate temporary GUIDs, timestamps or unrelated radio fields.
    internal readonly record struct Capture(string Id, long ReceivedAt, long? SenderTimestamp,
        byte[] PacketPayload, int PathLength, byte[] PathNodes, double? Snr, int? Rssi);

    private static BeaconQueuedMessage? FromSync(MessageRecord message, ChannelRecord channel, byte channelHash)
    {
        // MatchBatch validates the name and key once per batch. Keep this method scoped to
        // the channel that was actually read, never a caller-supplied hash or private key.
        var secret = channel.Secret;
        // Initial sync sorts by sender time. Live messages sort by arrival. Never try
        // this for a send, a DM, or a previously recorded path whose log was cleared.
        if (message is not { Direction: (int)MessageDirection.Incoming, Status: (int)MessageStatus.Delivered,
                ContactId: null, ChannelIndex: not null, PathNodes: null, RouteType: -1, TextType: 0,
                TimestampCorrected: false, SenderTimestamp: null, SenderName.Length: > 0 and <= 64,
                Text.Length: > 0 and <= 255 } || message.SortDate != message.Timestamp * 1000 ||
            channel.RadioId != message.RadioId || channel.Idx != message.ChannelIndex) return null;

        // ChannelMessageFormat.Parse trims both fields. Some keyboards append a
        // space. Never loosen sender, body, timestamp, type or channel matching.
        var body = $"{message.SenderName}: {message.Text}";
        string Candidate(string text)
        {
            var encrypted = ChannelCrypto.Encrypt(message.WireTimestamp, 0, text, secret);
            return BeaconChatLocal.GroupHash([channelHash, .. encrypted]);
        }
        return new BeaconQueuedMessage(Candidate(body), Candidate(body + " "), channelHash,
            DateTimeOffset.FromUnixTimeSeconds(message.WireTimestamp));
    }

    internal static void MatchBatch(ChannelRecord channel, IEnumerable<MessageRecord> messages, IEnumerable<Capture> rows,
        Func<IEnumerable<MessageRepeatRecord>> readLinks, Dictionary<string, BeaconChatLocal> result, CancellationToken ct,
        Dictionary<string, BeaconQueuedMessage>? queued = null)
    {
        if (!IsEligible(channel)) return;
        var secret = channel.Secret;
        var channelHash = ChannelCrypto.ChannelHash(secret);
        HashSet<long>? recorded = queued == null ? null : [];
        var decoded = new Dictionary<byte[], Packet?>(PayloadComparer);
        var packets = new Dictionary<MessageKey, List<Candidate>>();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.SenderTimestamp is { } stamp) recorded?.Add(stamp);
            if (row.PacketPayload is not { Length: > 0 } || row.PathNodes is null ||
                row.PathLength is < 0 or > byte.MaxValue ||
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
            if (!packets.TryGetValue(key, out var matches))
            {
                // Invalid or conflicting RX evidence must never become a fallback match.
                if (queued != null && recorded?.Contains(message.WireTimestamp) == false &&
                    FromSync(message, channel, channelHash) is { } candidate)
                    queued[message.Id] = candidate;
                continue;
            }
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
