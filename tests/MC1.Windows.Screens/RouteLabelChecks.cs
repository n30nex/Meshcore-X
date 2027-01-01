using MC1.Core.Localization;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

internal static class RouteLabelChecks
{
    internal static void Run()
    {
        static ReceptionHop Hop(char id, string name) =>
            new("test", new BeaconHop(new string(id, 2), name, "high", new string(id, 64)));
        static ReceptionRow Row(params ReceptionHop[] hops) =>
            new("Local", null, DateTimeOffset.UnixEpoch, "", hops, "");
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        var warehouse = Hop('A', "West industrial warehouse");
        var hill = Hop('B', "North hill relay");
        var park = Hop('C', "Park");
        var river = Hop('D', "River");
        var mill = Hop('E', "Mill");
        var gate = Hop('F', "Gate");
        var rows = new[] {
            Row(warehouse, hill, park, mill, gate),
            Row(warehouse, hill, river, mill, gate),
            Row(warehouse, hill, river, mill),
            Row(warehouse, hill, river, mill, new ReceptionHop("test", new BeaconHop("77", "Unknown", "ambiguous")))
        };
        var paths = ReceptionPath.Group(rows);
        ReceptionPath Card(int i) => paths.Single(p => p.Arrivals.Contains(rows[i]));
        Check(paths.Length == 4 && Card(0).CardLabel.StartsWith(L.F("{0} hops", 5) + " · … → Park") &&
              Card(1).CardLabel.StartsWith(L.F("{0} hops", 5) + " · … → River") &&
              Card(2).CardLabel.StartsWith(L.F("{0} hops", 4) + " · … → Mill") && Card(3).CardLabel.EndsWith("77?"),
              "The first line should identify the branch, final hop or uncertain relay.");
        Check(paths.All(p => p.Label == p.Arrivals[0].Route &&
              p.Summary.StartsWith(p.Label) && p.Details.StartsWith(p.Label)),
              "Keep complete paths available for accessibility, hover and inspection.");

        var shortPaths = ReceptionPath.Group([Row(), Row(park, river)]);
        Check(shortPaths.All(p => p.Label == p.CardLabel), "Short and direct routes need no abbreviation.");
        var namesakes = ReceptionPath.Group([Row(park), Row(Hop('1', "Park")), Row(park)]);
        Check(namesakes.Length == 2 && namesakes[0].CardLabel != namesakes[1].CardLabel &&
              namesakes[0].Summary != namesakes[1].Summary &&
              namesakes.Sum(p => p.Arrivals.Count) == 3, "Duplicate station names must not hide distinct paths.");
        var branches = ReceptionPath.Group([Row(warehouse, park, mill, gate), Row(warehouse, river, mill, gate),
            Row(warehouse, park, river, gate)]);
        Check(branches.All(p => p.CardLabel.EndsWith("Gate") && p.CardLabel.Contains(L.F("{0} hops", 4))) &&
              branches.Select(p => p.CardLabel).Distinct().Count() == 3,
              "A rejoined path should identify its branch and last relay.");
        var similar = ReceptionPath.Group([Row(Hop('1', "Very long shared station heading East")),
            Row(Hop('2', "Very long shared station heading West"))]);
        Check(similar.Select(p => p.CardLabel[..8]).Distinct().Count() == 2 &&
              similar.All(p => p.Summary.Contains(p.Label)), "Differentiate long names ahead of truncation.");
        Console.WriteLine("PASS Compact path cards distinguish shared prefixes, shared tails and duplicate names");
    }
}
