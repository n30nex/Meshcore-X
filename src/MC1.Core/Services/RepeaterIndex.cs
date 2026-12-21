using MC1.Core.Data;
using MC1.Core.Models;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>Radio-local identity index. Missing, blocked and ambiguous prefixes never produce a relay.</summary>
public sealed class RepeaterIndex
{
    internal Dictionary<string, ActivityStation> Stations { get; } = new();
    internal HashSet<string> Blocked { get; } = [];
    private readonly Dictionary<string, string?> _prefixes = new();
    private readonly string _radio;
    public IReadOnlyCollection<ActivityStation> Repeaters { get; }

    public static RepeaterIndex Load(AppDatabase db, string radioId) => new(db, radioId);

    private RepeaterIndex(AppDatabase db, string radioId)
    {
        _radio = radioId;
        var repeaters = new HashSet<string>();
        foreach (var d in db.GetDiscoveredNodes(radioId).Where(d => d.PublicKey.Length == 32))
        {
            var key = Convert.ToHexString(d.PublicKey);
            Stations[key] = new(key, d.Name, d.Latitude, d.Longitude) { IsRepeater = d.ContactType == ContactType.Repeater };
            if (d.ContactType == ContactType.Repeater) repeaters.Add(key);
        }
        foreach (var c in db.GetContacts(radioId).Where(c => c.PublicKey.Length == 32))
        {
            var key = Convert.ToHexString(c.PublicKey);
            var station = new ActivityStation(key, c.DisplayName, c.Latitude, c.Longitude);
            if (c.ContactType == ContactType.Repeater) repeaters.Add(key);
            if (!station.Located && Stations.TryGetValue(key, out var d))
                station = d with { Name = c.DisplayName };
            Stations[key] = station with { IsRepeater = repeaters.Contains(key) };
            if (c.IsBlocked) Blocked.Add(key);
        }

        // Retain collisions even when one candidate lacks coordinates or is blocked.
        foreach (var key in repeaters)
            for (int n = 2; n <= 6; n += 2)
                if (!_prefixes.TryAdd(key[..n], key)) _prefixes[key[..n]] = null;

        Repeaters = Stations.Values.Where(s => s.IsRepeater && !Blocked.Contains(s.Key)).ToArray();
    }

    public ActivityStation? Find(string publicKeyHex) =>
        Stations.GetValueOrDefault(publicKeyHex.ToUpperInvariant()) is { IsRepeater: true } station &&
        !Blocked.Contains(station.Key) ? station : null;

    internal string? Resolve(byte[] nodes, int offset, int width) =>
        _prefixes.GetValueOrDefault(Convert.ToHexString(nodes, offset, width));

    // Only floods carry a traversed path. Directed frames can list remaining hops.
    internal static bool TryPath(int type, int length, byte[]? nodes, out int width)
    {
        width = 0;
        if (type != (int)RouteType.Flood && type != (int)RouteType.TcFlood ||
            length is < 0 or > 255 || PathEncoding.Decode((byte)length) is not { } path ||
            (nodes?.Length ?? 0) != path.ByteLength || path.ByteLength > PathEncoding.MaxPathBytes)
            return false;
        width = path.HashSize;
        return true;
    }

    public ActivityStation? FinalHop(RxLogRecord rx)
    {
        if (rx.RadioId != _radio || !TryPath(rx.RouteType, rx.PathLength, rx.PathNodes, out var width))
            return null;
        if (rx.PathNodes is { Length: > 0 } path)
            return Resolve(path, path.Length - width, width) is { } key ? Find(key) : null;
        return rx.PayloadType == (int)PayloadType.Advert && rx.PacketPayload.Length >= 100
            ? Find(Convert.ToHexString(rx.PacketPayload, 0, 32)) : null;
    }
}
