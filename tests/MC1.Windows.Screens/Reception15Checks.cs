using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;

internal static class Reception15Checks
{
    // Exercise a second load using WorkspaceChecks' synthetic HTTP handler. The
    // user can still change filters and selections while this request is pending.
    internal static void CheckRefresh(Window window, ConversationViewModel chat,
        MessageReceptionViewModel original, MessageItemViewModel message, BeaconChatLocal packet,
        HttpClient http, Action<int> pump)
    {
        ScrollViewer Viewer(MessageReceptionViewModel vm) => window.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(s => s.Name == "DetailsScroll" && s.DataContext == vm);

        var first = packet.Receptions.Min(r => r.ReceivedAt);
        var refresh = new MessageReceptionViewModel(message, packet,
            new(packet.PacketHash, 2, first, first.AddSeconds(1)), new BeaconService("YKF", http));
        var loading = refresh.LoadAsync(default);
        original.BeaconPathsCommand.Execute(null);
        original.FocusArrivalCommand.Execute(original.DisplayRows[^1]);
        original.RadioDetails = true;
        original.Comparison!.IndexA = 4;
        original.Comparison.IndexB = 1;
        pump(120);
        var viewer = Viewer(original);
        viewer.Offset = new Vector(0, 64);
        pump(100);
        var offset = viewer.Offset.Y;
        var end = DateTime.UtcNow.AddSeconds(8);
        while (!loading.IsCompleted && DateTime.UtcNow < end) pump(35);
        if (!loading.IsCompleted) throw new TimeoutException("Reception fixture refresh timed out");
        loading.GetAwaiter().GetResult();
        refresh.RestoreState(original);
        chat.Reception = refresh;
        pump(160);
        if (!refresh.BeaconOnly || !refresh.RadioDetails || refresh.DisplayRows.Count != 3 ||
            refresh.Selected != refresh.DisplayRows[^1] || !refresh.DisplayRows[^1].Highlighted ||
            refresh.Comparison is not { IndexA: 4, IndexB: 1 } ||
            offset < 1 || Math.Abs(Viewer(refresh).Offset.Y - offset) > 1)
            throw new InvalidOperationException("Refreshing Beacon lost focus, filter, comparison, details or scroll position");
        refresh.ShowAllCommand.Execute(null);
        if (refresh.HasFocus || refresh.DisplayRows.Count != 5 || refresh.Timeline.Any(r => r.Highlighted))
            throw new InvalidOperationException("Show all should restore every local and Beacon path");
        original.ShowAllCommand.Execute(null);
        original.RadioDetails = false;
        original.ScrollOffset = 0;
        chat.Reception = original;
        pump(100);
        Console.WriteLine("PASS Beacon refresh restores receiver focus, source, A/B choices, details and scroll position");
    }

    public static void Run()
    {
        static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }

        var at = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var hill = new ReceptionHop("test", new BeaconHop("BB", "Hill", "high", new string('B', 64), 45, -76));
        var park = new ReceptionHop("test", new BeaconHop("CC", "Park", "high", new string('C', 64), 45.1, -76));
        var remote = new ReceptionRow("Lake", "lake", at, "", [hill], "First") { Rssi = -34 };
        var first = new ReceptionRow("My radio", null, at.AddMilliseconds(70), "", [hill], "+70 ms") { Rssi = -99 };
        var best = new ReceptionRow("My radio", null, at.AddMilliseconds(170), "", [hill, park], "+170 ms") { Rssi = -72 };
        ReceptionRow[] rows = [remote, first, best];
        ReceptionRow.RankSignals(rows);
        Check(best.SignalTag == "Strongest" && !remote.HasTag && !first.HasTag, "Signal levels belong to one receiver");
        var routes = rows.Select(r => new PropagationRoute(r.Receiver, r.At,
            [new("Sender", null, null), .. r.Hops.Select(h => h.Point),
                new(r.Receiver, 45.05, r.Local ? -76.1 : -75.8)])).ToArray();
        var comparison = new PathComparisonViewModel(rows, routes);
        Check(comparison.A.Row == first && comparison.B.Row == best, "Compare the first local arrival with the strongest different path");
        Check(comparison.Pair.Insight.Contains("100 ms") && comparison.Pair.Common.Contains("Hill") &&
            !comparison.Pair.HasUncertainty, "Show the arrival gap and verified repeater");
        comparison.SuggestFor(remote);
        Check(comparison.A.Row == remote && comparison.B.Row == first &&
            comparison.Pair.Insight.Contains("reported"), "Report separate receiver times without implying synchronized clocks");
        var plot = ReceptionMiniMap.BuildPlot(routes, rows, first);
        Check(plot.Lines.Count(l => !l.Dashed) == 1 && plot.Lines.Count(l => l.Dashed) == 3,
            "Highlight one route and dim alternatives");

        var tie = new ReceptionRow("My radio", null, at, "", [], "First") { Rssi = -72 };
        ReceptionRow.RankSignals([tie, best]);
        Check(!tie.HasTag && !best.HasTag, "No winner for equal readings");
        var snr = new ReceptionRow("Hill", "hill", at, "", [], "First") { Snr = 4 };
        var weaker = new ReceptionRow("Hill", "hill", at, "", [], "+1 s") { Snr = 2 };
        ReceptionRow.RankSignals([snr, weaker]);
        Check(snr.SignalTag == "Clearest" && !weaker.HasTag, "Only call a signal strongest when RSSI is available");
        ReceptionRow.RankSignals([snr, new("Hill", "hill", at, "", [], "")]);
        Check(!snr.HasTag, "Avoid ranking partial observations");
        var uncertain = ComparisonChecks.Example().Pair;
        Check(uncertain.HasUncertainty && !uncertain.Common.Contains("Hill"), "Keep local candidates out of shared repeaters");
    }
}
