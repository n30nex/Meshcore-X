using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    // A report needs candidates for its recorded hop prefixes only. Keep every key
    // in those buckets (including blocked keys) for collision detection and the
    // full-key contact/discovery merge. ResolveLocal checks each complete prefix.
    public LocalRelay[] GetReceptionRelays(string radioId, IEnumerable<string> hops)
    {
        var prefixes = hops.Where(h => h.Length >= 2).Select(h => h[..2].ToUpperInvariant()).Distinct().ToArray();
        if (prefixes.Length == 0) return [];

        using var db = Open();
        var args = new { radioId, prefixes };
        var contacts = db.Query<ContactRecord>("""
            SELECT Id, RadioId, PublicKey, Name, Nickname, Type, Latitude, Longitude, IsBlocked
            FROM Contacts WHERE RadioId = @radioId AND hex(substr(PublicKey, 1, 1)) IN @prefixes
            """, args);
        var discovered = db.Query<DiscoveredNodeRecord>("""
            SELECT Id, RadioId, PublicKey, Name, Type, Latitude, Longitude
            FROM DiscoveredNodes WHERE RadioId = @radioId AND hex(substr(PublicKey, 1, 1)) IN @prefixes
            """, args);
        return LocalRelay.Snapshot(contacts, discovered).Where(r => r.Type == ContactType.Repeater).ToArray();
    }
}
