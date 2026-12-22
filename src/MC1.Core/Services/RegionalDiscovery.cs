using MC1.Core.Data;
using MeshCore;

namespace MC1.Core.Services;

public sealed record RegionalService(BeaconNode Node, ContactType Type);

public sealed partial class BeaconService
{
    /// <summary>Public advertisements for rooms and sensors. Presence does not imply open admission.</summary>
    public async Task<IReadOnlyList<RegionalService>> GetCommunityServicesAsync(CancellationToken ct = default)
    {
        var results = new List<RegionalService>();
        foreach (var type in new[] { ContactType.Room, ContactType.Sensor })
        {
            var route = $"nodes?iata={Region}&type={(int)type}&limit=100&sort=lastSeen&order=desc";
            await foreach (var row in ReadPagesAsync<Node>(route, 1, ct).ConfigureAwait(false))
                if (row.NodeType == (int)type && row.ToModel(Region) is { RegionLastHeard: not null } node)
                    results.Add(new(node, type));
        }
        return results.OrderByDescending(x => x.Node.RegionLastHeard).DistinctBy(x => x.Node.PublicKey).ToArray();
    }
}

/// <summary>The public channel list is global. Match a local capture to the region's packet index
/// before claiming regional activity. A hashtag label or a one-byte channel hash isn't an identity.</summary>
public sealed record ChannelActivity(string Name, int Slot, int Local, int Regional, DateTimeOffset? LastLocal)
{
    public static IReadOnlyList<ChannelActivity> Read(AppDatabase db, string radio,
        IReadOnlyDictionary<string, BeaconChannelSummary> index, DateTimeOffset now, CancellationToken ct = default)
    {
        var results = new List<ChannelActivity>();
        var since = now.AddHours(-48);
        foreach (var ch in db.GetChannels(radio).Where(BeaconChatLocal.IsEligible))
        {
            ct.ThrowIfCancellationRequested();
            var messages = db.GetChannelMessages(radio, ch.Idx, 200);
            var captures = db.GetBeaconChatIndex(radio, ch.Idx, messages, ct).Values
                .Where(p => p.Receptions.Any(r => r.ReceivedAt >= since && r.ReceivedAt <= now))
                .DistinctBy(p => p.PacketHash).ToList();
            var last = captures.SelectMany(p => p.Receptions).Where(r => r.ReceivedAt <= now)
                .Select(r => (DateTimeOffset?)r.ReceivedAt).Max();
            results.Add(new(ch.IsPublic ? "Public" : ch.Name, ch.Idx, captures.Count,
                captures.Count(p => index.ContainsKey(p.PacketHash)), last));
        }
        // A channel slot may have been replaced by a radio sync while we read its captures.
        var current = db.GetChannels(radio).Where(BeaconChatLocal.IsEligible).ToDictionary(c => c.Idx);
        return results.Where(row => current.TryGetValue(row.Slot, out var c) && (c.IsPublic ? "Public" : c.Name) == row.Name)
            .OrderByDescending(row => row.Regional).ThenByDescending(row => row.LastLocal).ToArray();
    }
}
