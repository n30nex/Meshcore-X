using MC1.Core.Data;
using MC1.Core.Models;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>One candidate per full key, including blocked keys for collision detection only.</summary>
public sealed record LocalRelay(string Key, string Name, double Latitude, double Longitude,
    ContactType Type, ContactRecord? Contact)
{
    public bool Blocked => Contact?.IsBlocked == true;
    public bool Located => !Blocked && (Latitude != 0 || Longitude != 0);

    public static LocalRelay[] Snapshot(IEnumerable<ContactRecord> contacts, IEnumerable<DiscoveredNodeRecord> discovered)
    {
        var byKey = new Dictionary<string, LocalRelay>();
        foreach (var d in discovered.Where(n => n.PublicKey.Length == 32 && n.ContactType is ContactType.Repeater or ContactType.Room))
        {
            var key = Convert.ToHexString(d.PublicKey);
            byKey[key] = new(key, d.Name, d.Latitude, d.Longitude, d.ContactType, null);
        }
        foreach (var c in contacts.Where(n => n.PublicKey.Length == 32))
        {
            var key = Convert.ToHexString(c.PublicKey);
            byKey.TryGetValue(key, out var prior);
            if (c.ContactType is not (ContactType.Repeater or ContactType.Room) && prior is null) continue;
            var type = c.ContactType is ContactType.Repeater or ContactType.Room ? c.ContactType : prior!.Type;
            byKey[key] = new(key, c.DisplayName,
                c.HasLocation ? c.Latitude : prior?.Latitude ?? 0,
                c.HasLocation ? c.Longitude : prior?.Longitude ?? 0, type, c);
        }
        return byKey.Values.ToArray();
    }
}

/// <summary>
/// Resolve the hops of one route or message using at most one contacts read and
/// one discovery read. A new operation gets a fresh lookup, even after a radio switch.
/// </summary>
public sealed class HopLookup
{
    private readonly AppDatabase _db;
    private readonly string? _radio;
    private IReadOnlyList<ContactRecord>? _contacts;
    private IReadOnlyList<DiscoveredNodeRecord>? _discovered;
    private readonly Dictionary<string, Match> _matches = new();
    private LocalRelay[]? _nodes;
    private readonly Dictionary<(string, bool), (string? Name, (double Lat, double Lon)? Position)> _relays = new();
    private readonly record struct Match(string? Name, (double Lat, double Lon)? Position, ContactRecord? Trace);

    internal HopLookup(AppDatabase db, string? radio) => (_db, _radio) = (db, radio);

    public string? Name(byte[] hash) => Find(hash).Name;
    public (double Lat, double Lon)? Location(byte[] hash) => Find(hash).Position;
    public ContactRecord? TraceContact(byte[] hash) => Find(hash).Trace;

    // A received flood route can only be attributed to repeaters. Unlike generic
    // path display, a companion sharing a prefix is never a fallback position.
    public (string? Name, (double Lat, double Lon)? Position) Repeater(byte[] hash, bool trace = false)
    {
        if (_radio is null || hash.Length < 1 || hash.Length > (trace ? 4 : 3)) return default;
        var key = Convert.ToHexString(hash);
        if (_relays.TryGetValue((key, trace), out var cached)) return cached;
        _contacts ??= _db.GetContacts(_radio);
        _nodes ??= LocalRelay.Snapshot(_contacts, Discovered);
        var matches = _nodes.Where(c => (trace || c.Type == ContactType.Repeater) &&
            c.Key.StartsWith(key, StringComparison.Ordinal)).Take(2).ToArray();
        if (matches is not [{ Blocked: false } node]) return _relays[(key, trace)] = default;
        return _relays[(key, trace)] = (node.Name, node.Located ? (node.Latitude, node.Longitude) : null);
    }

    private Match Find(byte[] hash)
    {
        if (_radio is null || hash.Length == 0) return default;
        var key = Convert.ToHexString(hash);
        if (!_matches.TryGetValue(key, out var result))
            _matches[key] = result = Resolve(hash);
        return result;
    }

    private Match Resolve(byte[] hash)
    {
        // Prefer repeaters. A short prefix can match more than one node of the
        // same priority. Don't combine one node's name with another's location.
        _contacts ??= _db.GetContacts(_radio!);
        var contacts = _contacts.Where(c => c.PublicKey.StartsWith(hash)).ToArray();
        var repeaters = contacts.Where(c => c.ContactType == ContactType.Repeater).Take(2).ToArray();
        if (repeaters.Length > 0) contacts = repeaters;
        if (contacts.Length > 1) return default;
        if (contacts.Length == 1)
        {
            var c = contacts[0];
            var trace = c.ContactType is ContactType.Repeater or ContactType.Room ? c : null;
            if (c.HasLocation) return new(c.DisplayName, (c.Latitude, c.Longitude), trace);
            var same = Discovered.FirstOrDefault(n => n.HasLocation && n.PublicKey.AsSpan().SequenceEqual(c.PublicKey));
            return new(c.DisplayName, same is null ? null : (same.Latitude, same.Longitude), trace);
        }

        var nodes = Discovered.Where(n => n.PublicKey.StartsWith(hash)).Take(2).ToArray();
        if (nodes.Length != 1) return default;
        var node = nodes[0];
        return new(node.Name, node.HasLocation ? (node.Latitude, node.Longitude) : null, null);
    }

    private IReadOnlyList<DiscoveredNodeRecord> Discovered => _discovered ??= _db.GetDiscoveredNodes(_radio!);
}
