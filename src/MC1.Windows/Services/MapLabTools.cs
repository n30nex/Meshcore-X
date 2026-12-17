using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.ViewModels;
using MeshCore;

namespace MC1.Windows.Services;

public static class MapLabTools
{
    internal static int MapScore(BeaconChatLocal packet, HopLookup lookup)
    {
        var score = 0;
        foreach (var arrival in packet.Receptions.OrderBy(r => r.ReceivedAt).Take(2))
        {
            PropagationPoint? previous = null;
            foreach (var hash in arrival.Hops)
            {
                var next = Relay(lookup, Convert.FromHexString(hash));
                if (previous != null && previous.ConnectsTo(next) && previous.Location != next.Location) score++;
                previous = next;
            }
        }
        return score;
    }

    public static async Task InspectAsync(IReadOnlyList<PropagationRoute> routes)
    {
        if (AppHost.Main is not { } main) return;
        var vm = new PathInspectorViewModel(main, routes);
        try { await AppHost.Dialogs.ShowDialog(vm, "Hops & terrain", 920, 740); }
        finally { vm.Terrain.CancelAnalysis(); }
    }

    // Only flood packets carry a history of repeaters that have already relayed
    // the packet. A direct packet may carry a remaining route instead.
    internal static IReadOnlyList<PropagationRoute> FromLog(IEnumerable<RxLogRecord> rows,
        HopLookup lookup, (double Lat, double Lon)? self)
    {
        var routes = new List<PropagationRoute>();
        var seen = new HashSet<string>();
        foreach (var row in rows)
        {
            if (row.RouteType is not ((int)RouteType.Flood or (int)RouteType.TcFlood) ||
                row.PathLength is < 1 or > 255 || row.PathNodes is not { Length: > 0 and <= PathEncoding.MaxPathBytes } bytes ||
                PathEncoding.Decode((byte)row.PathLength) is not { } path || path.ByteLength != bytes.Length ||
                row.ReceivedAt is < 0 or > 253402300799999L) continue;
            var hashes = PathEncoding.HopHexes(bytes, path.HashSize);
            var id = string.Join(" · ", hashes);
            if (!seen.Add(id)) continue;
            var points = hashes.Select(h => Relay(lookup, Convert.FromHexString(h))).ToList();
            points.Add(new("Local radio", self?.Lat, self?.Lon));
            routes.Add(new(id, Time.FromMs(row.ReceivedAt), points));
            if (routes.Count == 40) break;
        }
        return routes;
    }

    internal static PropagationPoint Relay(HopLookup lookup, byte[] hash, bool trace = false)
    {
        var (name, position) = lookup.Repeater(hash, trace);
        return new(name ?? "Unknown relay", position?.Lat, position?.Lon)
        {
            Hash = Convert.ToHexString(hash), Trace = trace
        };
    }
}
