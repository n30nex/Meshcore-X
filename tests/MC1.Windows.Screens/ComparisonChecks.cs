using MC1.Core.Services;
using MC1.Windows.ViewModels;

internal static class ComparisonChecks
{
    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    internal static PathComparisonViewModel Example()
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        static ReceptionHop Relay(string label, char key, double lat, double lon) =>
            new("radio", new BeaconHop("A1", label, "high", "A1" + new string(key, 62), lat, lon));
        var ridge = Relay("Ridge", 'B', 45.4, -76);
        var valley = Relay("Valley", 'C', 45.7, -76.3);
        var hill = Relay("Hill", 'D', 45.8, -76.4);
        var unknown = new ReceptionHop("radio", new BeaconHop("A1", "Ambiguous", "ambiguous"));
        var local = new ReceptionHop("radio", new BeaconHop("A1", "Possible · Hill", "local", "A1" + new string('D', 62), 45.8, -76.4));
        ReceptionRow[] rows =
        [
            new("Tower", "private-id", at, "SNR 3 dB   RSSI -78 dBm", [ridge, valley, unknown, hill], "First"),
            new("My radio", null, at.AddMilliseconds(153), "SNR -2 dB   RSSI -96 dBm", [ridge, valley, local], "+153 ms"),
            new("My radio", null, at.AddSeconds(1), "", [], "+1 s"),
            new("Tower", "private-id", at.AddSeconds(2), "", [ridge, valley, ridge, valley], "+2 s")
        ];
        PropagationRoute[] routes = rows.Select(r => new PropagationRoute(r.Receiver, r.At,
            [new("Sender", null, null), .. r.Hops.Select(h => h.Point),
                r.Local ? new("My radio", 45.75, -76.2) : new("Tower", 45.5, -76.5)])).ToArray();
        return new(rows, routes);
    }

    public static void Run()
    {
        var vm = Example();
        Check(vm.IndexA == 1 && vm.IndexB == 0, "Prefer local and another receiver");
        vm.IndexA = -1;
        vm.IndexB = vm.Choices.Count;
        Check(vm.IndexA == 1 && vm.IndexB == 0, "Transient selection changes must not discard valid arrivals");
        Check(vm.Pair.Summary.Contains("1 matching unverified prefix"), "Compare ambiguous hashes separately");
        Check(vm.Pair.Split.Contains("S2") && vm.Pair.Split.Contains("unknown"), "An unknown hop obscures the split");
        Check(vm.Pair.Diagram.Shared == 2 && vm.Pair.Diagram.A.SequenceEqual([1, 2, -1]) &&
            vm.Pair.Diagram.B.SequenceEqual([1, 2, -1, 0]), "Ambiguous prefixes and local candidates must not count as shared");
        Check(vm.Pair.Lines.Count == 2 && vm.Pair.Lines.Count(l => l.Dashed) == 1, "Deduplicate shared links and leave gaps");
        Check(vm.Pair.Markers.Count == 5 && vm.Pair.Markers.Any(m => m.Badge == "S1"), "Identify shared markers");
        Check(vm.Export(false).RoundedDeltaMs is null && vm.Export(true).RoundedDeltaMs == -200, "Private preview and optional delay");
        Check(vm.Pair.Routes[1].Points[3].Hash == "A1", "Retain hash for inspection");
        Check(vm.HasEstimates && !vm.ShowEstimates && !vm.Pair.Routes[0].Points[3].Located, "Estimates default off");
        vm.ShowEstimates = true;
        Check(vm.Pair.Routes[0].Points[3].Located && !vm.Pair.Routes[1].Points[3].Located &&
            vm.Export(false).A.Last() == -1 && vm.Pair.Diagram.Shared == 2, "Estimate excludes ambiguous locations and never verifies identity");
        vm.ShowEstimates = false;
        vm.IndexA = 0;
        Check(vm.IndexB == 1 && vm.Export(true).RoundedDeltaMs == 200, "Choosing the other arrival swaps them");
        vm.IndexA = 2;
        Check(vm.Pair.Diagram.A.Length == 0 && vm.Pair.Diagram.Shared == 0 && vm.Pair.Lines.Count == 1, "Direct and local copies");
        Check(vm.Pair.Markers.Count(m => m.Badge == "AB") == 1, "One receiving station, two arrivals");
        vm.IndexB = 3;
        Check(vm.Pair.Lines.Count == 3 && vm.Pair.Lines.All(l => l.Dashed),
            "A loop on B alone draws repeated directed edges once without marking them shared");
        vm.IndexA = 1;
        Check(vm.Pair.Lines.Count == 3 && vm.Pair.Lines.Count(l => !l.Dashed) == 1,
            "A repeated edge on B also traversed by A counts as one shared link");
    }
}
