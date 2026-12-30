using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;
using static MC1.Windows.Services.CartoFeed;

namespace MC1.Windows.Services;

/// <summary>Private, per-radio map. Never appended to the public network or sent to CartoLite.</summary>
internal sealed class CartoRadio
{
    private const int Limit = 12000;
    private readonly Dictionary<string, string?> _relay = [];
    private readonly HashSet<string> _seen = [];
    private readonly Queue<(string Id, int Hops)> _entries = [];
    internal readonly HashSet<string> Channels = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Network World = new() { Ready = true, Connected = true };
    internal int Count => _seen.Count;
    internal long LastHeard { get; private set; }

    internal CartoRadio(IEnumerable<LocalRelay> relays)
    {
        foreach (var item in relays)
        {
            if (item.Type != ContactType.Repeater || item.Key.Length != 64) continue;
            // A blocked or unlocated match still makes a prefix ambiguous.
            for (int n = 2; n <= 6; n += 2)
            {
                var prefix = item.Key[..n];
                if (!_relay.TryAdd(prefix, item.Key)) _relay[prefix] = null;
            }
            if (item.Located && item.Latitude is >= -85 and <= 85 && item.Longitude is >= -180 and <= 180)
                World.Nodes[item.Key] = new(item.Latitude, item.Longitude, false, item.Name, true);
        }
    }

    internal static CartoRadio Load(MeshApp app, string radio, CancellationToken token)
    {
        var relays = LocalRelay.Snapshot(app.Db.GetContacts(radio), app.Db.GetDiscoveredNodes(radio));
        var map = new CartoRadio(relays);
        token.ThrowIfCancellationRequested();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var rows = app.Db.GetCartoReceptions(radio, now - 604800000L, now);
        for (int i = rows.Count - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            map.Add(rows[i], false);
        }
        return map;
    }

    // Match the history query and keep payloads and sender details off the UI queue.
    internal static RxLogRecord RouteOnly(RxLogRecord row) => new()
    {
        Id = row.Id, RadioId = row.RadioId, ReceivedAt = row.ReceivedAt, RouteType = row.RouteType,
        PathLength = row.PathLength, PathNodes = row.PathNodes, PayloadType = row.PayloadType,
        ChannelName = row.ChannelName, PacketHash = row.PacketHash
    };

    internal Hop[] Add(RxLogRecord row, bool live)
    {
        if (!_seen.Add(row.Id)) return [];
        if (row.ReceivedAt <= World.Now + 60_000) LastHeard = Math.Max(LastHeard, row.ReceivedAt);
        var channel = row.ChannelName is { Length: > 0 and <= 100 } value ? value : null;
        if (channel != null) Channels.Add(channel);
        string kind = row.Payload switch
        {
            PayloadType.GroupText or PayloadType.TextMessage => "Text",
            PayloadType.Advert => "Advert",
            PayloadType.Ack => "ACK",
            PayloadType.Trace => "Trace",
            _ => "Other"
        };
        string? last = null;
        List<Hop>? hops = null;
        int count = 0;
        // A single located hop gets a pulse. Never join across an unresolved hop.
        void Record(string a, string b, int step)
        {
            var link = new Link(a, b, row.ReceivedAt, kind, channel, row.PacketHash, step);
            World.Links[row.Id + "/" + count++] = link;
            if (live) (hops ??= []).Add(new(World.Nodes[a], World.Nodes[b], link));
        }
        // Directed packets carry their remaining route. Count the reception but
        // only use traversed flood paths as evidence of links or station pulses.
        if (row.RouteType is ((int)RouteType.Flood or (int)RouteType.TcFlood) &&
            row.PathLength is >= 1 and <= 255 && row.PathNodes is { Length: > 0 and <= PathEncoding.MaxPathBytes } bytes &&
            PathEncoding.Decode((byte)row.PathLength) is { } path && path.ByteLength == bytes.Length)
        {
            int width = path.HashSize, n = path.HopCount, start = 0;
            for (var i = 0; i <= n; i++)
            {
                string? key = i == n ? null : _relay.GetValueOrDefault(Convert.ToHexString(bytes, i * width, width));
                if (key == null || !World.Nodes.ContainsKey(key))
                {
                    if (last != null && i == start + 1) Record(last, last, start);
                    last = null;
                    start = i + 1;
                    continue;
                }
                if (last != null) Record(last, key, i - 1);
                last = key;
            }
        }
        _entries.Enqueue((row.Id, count));
        while (_entries.Count > Limit || World.Links.Count > 48000)
        {
            var removed = _entries.Dequeue();
            _seen.Remove(removed.Id);
            for (int i = 0; i < removed.Hops; i++) World.Links.Remove(removed.Id + "/" + i);
        }
        return hops?.ToArray() ?? [];
    }
}
