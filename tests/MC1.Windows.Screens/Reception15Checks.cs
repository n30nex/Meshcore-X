using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Core.Localization;
using MC1.Windows.Controls;
using MC1.Windows.Views;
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
        var offline = new BeaconService("", http);
        var empty = new MessageReceptionViewModel(message, packet with { Receptions = [] }, null, offline);
        if (empty.HasRoutes || empty.VisibleRoutes().Count != 0 || empty.ReceptionSummary != L.T("No receptions"))
            throw new InvalidOperationException("A missing capture must leave a usable empty panel");
        var copies = Enumerable.Range(1, 5).Select(i =>
            new BeaconChatReception(first.AddSeconds(i), [i.ToString("X2")], null, null)).ToArray();
        var busy = new MessageReceptionViewModel(message, packet with { Receptions = copies }, null, offline);
        if (!busy.HasMorePaths || busy.RouteChoices.Count != 3 || busy.VisibleRoutes().Count != copies.Length)
            throw new InvalidOperationException("Preview the first three paths without discarding older arrivals");
        busy.TogglePathsCommand.Execute(null);
        busy.PickRouteCommand.Execute(busy.RouteChoices[^1]);
        if (busy.RouteChoices.Count != 0 || busy.Selected?.At != copies[^1].ReceivedAt ||
            busy.VisibleRoutes().Count != 1)
            throw new InvalidOperationException("Every path must be reachable beyond the preview");
        var focus = busy.CaptureFocus()!;
        var restored = new MessageReceptionViewModel(message, packet with { Receptions = copies }, null, offline);
        restored.ResumeFocus(focus with { Hash = "different" });
        restored.ResumeFocus(focus with { Radio = "other" });
        restored.ResumeFocus(focus with { Channel = (byte)(focus.Channel ^ 1) });
        restored.ResumeFocus(focus with { Region = "YKF" });
        restored.ResumeFocus(focus with { At = first.AddMinutes(1) });
        if (restored.TimelineExpanded || restored.Selected != null || restored.HasFocusedPath)
            throw new InvalidOperationException("An unrelated report or absent arrival must not reopen a route");
        restored.ShowTimelineCommand.Execute(null);
        if (restored.CaptureFocus() != null)
            throw new InvalidOperationException("Changing views must cancel a pending Beacon selection");
        busy.ShowTimelineCommand.Execute(null);
        if (busy.DisplayRows.Count != copies.Length || busy.HasFocusedPath || busy.Selected != null)
            throw new InvalidOperationException("Timeline should return to the complete report");
        var refresh = new MessageReceptionViewModel(message, packet,
            new(packet.PacketHash, 2, first, first.AddSeconds(1)), new BeaconService("YKF", http));
        var loading = refresh.LoadAsync(default);
        original.ShowPathsCommand.Execute(null);
        pump(80);
        var summary = Viewer(original);
        if (original.DisplayRows.Count != 5 || original.Paths.Count != 3 || original.TimelineExpanded ||
            summary.GetVisualDescendants().OfType<Button>().Any(b => b.DataContext is ReceptionRow))
            throw new InvalidOperationException("The grouped view should defer timeline rows");
        var shared = original.Paths.First(p => p.HeardLocally && p.Stations == 2);
        var pathButton = summary.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Classes.Contains("path") && ReferenceEquals(b.DataContext, shared));
        static void CheckSummary(Button button, string label)
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(button);
            if (peer.GetName() != label || peer.GetChildren().Count != 0 || peer.GetProvider<IInvokeProvider>() == null)
                throw new InvalidOperationException("A reception row needs one named, invokable automation stop");
        }
        CheckSummary(pathButton, shared.Summary);
        pathButton.Command!.Execute(pathButton.CommandParameter);
        if (!original.TimelineExpanded || original.DisplayRows.Count != 2 ||
            !original.DisplayRows.Any(r => r.Local) || !original.DisplayRows.Any(r => !r.Local))
            throw new InvalidOperationException("One path must include every receiver, including local copies");
        original.FocusArrivalCommand.Execute(original.DisplayRows[^1]);
        original.RadioDetails = true;
        pump(120);
        var viewer = Viewer(original);
        viewer.Offset = new Vector(0, 64);
        pump(100);
        var offset = viewer.Offset.Y;
        var firstButton = viewer.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Classes.Contains("row") && b.DataContext == original.DisplayRows[0]);
        CheckSummary(firstButton, original.DisplayRows[0].ArrivalLabel);
        var end = DateTime.UtcNow.AddSeconds(8);
        while (!loading.IsCompleted && DateTime.UtcNow < end) pump(35);
        if (!loading.IsCompleted) throw new TimeoutException("Reception fixture refresh timed out");
        loading.GetAwaiter().GetResult();
        refresh.RestoreState(original);
        chat.Reception = refresh;
        pump(160);
        if (refresh.FocusedPath?.Key != shared.Key || !refresh.TimelineExpanded ||
            !refresh.RadioDetails || refresh.DisplayRows.Count != 2 ||
            refresh.Selected != refresh.DisplayRows[^1] || !refresh.DisplayRows[^1].Highlighted ||
            offset < 1 || Math.Abs(Viewer(refresh).Offset.Y - offset) > 1)
            throw new InvalidOperationException("Refreshing Beacon lost focus, filter, details or scroll position");
        if (Viewer(refresh) != viewer || firstButton.DataContext != refresh.DisplayRows[0] ||
            viewer.GetVisualDescendants().OfType<Button>().Any(b => b.DataContext is ReceptionRow r && !refresh.DisplayRows.Contains(r)))
            throw new InvalidOperationException("Panel must reuse controls and release rows from the previous report");
        CheckSummary(firstButton, refresh.DisplayRows[0].ArrivalLabel);
        // Exercise the real overlay and its Back button, with a scrolled,
        // filtered view. Merely testing RestoreState misses the close/reopen path.
        var replayButton = viewer.GetVisualDescendants().OfType<Button>().Single(b =>
            Avalonia.Automation.AutomationProperties.GetName(b) == L.T("Replay"));
        replayButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pump(80);
        var player = window.GetVisualDescendants().OfType<PropagationView>().Single();
        if (AppHost.Core.Messages.IsConversationOpen(chat.Key))
            throw new InvalidOperationException("Messages behind replay must not be marked read");
        player.FindControl<Button>("Return")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        pump(120);
        if (chat.Reception != refresh || refresh.FocusedPath?.Key != shared.Key ||
            !refresh.TimelineExpanded || refresh.Selected != refresh.DisplayRows[^1] ||
            !refresh.RadioDetails || Math.Abs(Viewer(refresh).Offset.Y - offset) > 1 ||
            !AppHost.Core.Messages.IsConversationOpen(chat.Key))
            throw new InvalidOperationException("Back from replay lost the focused path, arrival, scroll or active chat");
        Console.WriteLine("PASS Returning from replay preserves the path, selected arrival and scroll, and resumes reading");
        IEnumerable<ContentControl> Readings() => viewer.GetVisualDescendants().OfType<ContentControl>()
            .Where(c => c.Classes.Contains("readings"));
        if (!Readings().Where(c => c.IsEffectivelyVisible).Select(c => c.Content).SequenceEqual(refresh.DisplayRows))
            throw new InvalidOperationException("Radio details must follow the filtered arrivals after a refresh");
        firstButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        if (refresh.Selected != refresh.DisplayRows[0] || !refresh.Selected.Highlighted)
            throw new InvalidOperationException("A recycled arrival button must select the current route");
        refresh.ShowAllCommand.Execute(null);
        if (refresh.Selected != null || refresh.HasFocusedPath || refresh.DisplayRows.Count != 5 || refresh.Timeline.Any(r => r.Highlighted))
            throw new InvalidOperationException("Show all should restore every local and Beacon path");
        if (refresh.RouteChoices.Count != 0) throw new InvalidOperationException("Timeline should release the path cards");
        refresh.ShowPathsCommand.Execute(null);
        if (refresh.RouteChoices.Count != refresh.Paths.Count) throw new InvalidOperationException("Missing route choices");
        var path = refresh.Paths.First();
        refresh.PickRouteCommand.Execute(path);
        if (refresh.VisibleRoutes().Count != path.Arrivals.Count || !refresh.DisplayRows.SequenceEqual(path.Arrivals))
            throw new InvalidOperationException("Selecting a route must filter the map and timeline together");
        refresh.FocusArrivalCommand.Execute(refresh.DisplayRows[0]);
        if (refresh.VisibleRoutes().Count != 1 || refresh.VisibleRoutes().Single().Receiver != refresh.Selected?.Receiver)
            throw new InvalidOperationException("A single selected reception should isolate its own route");
        var stale = original.Paths[0];
        refresh.PickRouteCommand.Execute(stale);
        if (!ReferenceEquals(refresh.FocusedPath, path))
            throw new InvalidOperationException("An old path card cannot change focus after refresh");
        original.RestoreState(refresh);
        if (original.FocusedPath?.Key != path.Key || original.DisplayRows.Count != path.Arrivals.Count)
            throw new InvalidOperationException("Reload lost the grouped path");
        original.ShowAllCommand.Execute(null);
        original.RadioDetails = false;
        original.ScrollOffset = 0;
        chat.Reception = original;
        pump(100);
        if (!chat.AdvancedMode && Readings().Any(c => c.Content != null || c.IsEffectivelyVisible))
            throw new InvalidOperationException("Collapsed radio details must release earlier arrivals");
        Console.WriteLine("PASS Beacon refresh restores combined path, arrival focus, details and scroll position");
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
        var other = new ReceptionRow("Park", "park", at, "+5 dB", [hill], "");
        var direct = new ReceptionRow("Lake", "lake", at, "+2 dB", [], "");
        var paths = ReceptionPath.Group([remote, first, best, other, direct, remote]);
        Check(paths.Length == 3 && paths[0].Stations == 3 && paths[0].Arrivals.Count == 4 &&
            paths[0].Receivers == "Local · Lake ×2 +1" && paths[1].HeardLocally && paths[2].Label == L.T("Direct"),
            "Group exact local and Beacon paths together, count duplicate arrivals once per station");
        var common = ReceptionPath.SharedRelays(paths);
        Check(common.Count == 1 && common[hill.VerifiedKey!] == 2, "Count verified relays once per distinct path");
        Check(ReceptionPath.SharedRelays(ReceptionPath.Group([remote, first, other])).Count == 0,
            "Hearing the same route at multiple stations is not a branch");
        var localOnly = ReceptionPath.Group([first, first]);
        Check(localOnly.Length == 1 && localOnly[0].Stations == 1 && localOnly[0].Receivers == "Local ×2",
            "Local repeats stay available when Beacon is unavailable");
        Check(ReceptionPath.Group([]).Length == 0, "Missing observations create no paths");
        Check(direct.Signal.StartsWith(L.T("Direct")) && other.Signal.StartsWith(L.T("Last hop")), "Mark the measured leg");
        var ambiguous = new ReceptionHop("test", new BeaconHop("BB", "Hill", "ambiguous"));
        var uncertain = new ReceptionRow("Park", "park", at, "", [ambiguous], "");
        Check(ReceptionPath.Group([remote, uncertain]).Length == 2, "Never merge a hash collision into a confirmed route");
        Check(ReceptionPath.SharedRelays(ReceptionPath.Group([remote, uncertain])).Count == 0,
            "Ambiguous hashes cannot establish a common relay");
        var gap = new PropagationRoute("End", at, [hill.Point, ambiguous.Point, park.Point, new("End", 45.2, -76)]);
        Check(ReceptionTrace.ConnectedLegs(gap).Length == 1, "Selection pulse never crosses a missing hop");
        ReceptionRow.RankSignals(rows);
        Check(best.SignalTag == L.T("Strongest") && !remote.HasTag && !first.HasTag, "Signal levels belong to one receiver");
        var routes = rows.Select(r => new PropagationRoute(r.Receiver, r.At,
            [new("Sender", null, null), .. r.Hops.Select(h => h.Point),
                new(r.Receiver, 45.05, r.Local ? -76.1 : -75.8)])).ToArray();
        var overview = ReceptionMiniMap.BuildPlot(routes, rows, overview: true);
        Check(overview.Markers.Length == 2 && overview.Lines.Length == 0,
            "Crowded overviews show one pin per receiver location");
        var plot = ReceptionMiniMap.BuildPlot([routes[1]], [first]);
        Check(plot.Markers.Length == 2 && plot.Lines.Length == 1 && !plot.Lines[0].Dashed,
            "Isolate one arrival and fit just its route");

        var tie = new ReceptionRow("My radio", null, at, "", [], "First") { Rssi = -72 };
        ReceptionRow.RankSignals([tie, best]);
        Check(!tie.HasTag && !best.HasTag, "No winner for equal readings");
        var snr = new ReceptionRow("Hill", "hill", at, "", [], "First") { Snr = 4 };
        var weaker = new ReceptionRow("Hill", "hill", at, "", [], "+1 s") { Snr = 2 };
        ReceptionRow.RankSignals([snr, weaker]);
        Check(snr.SignalTag == L.T("Clearest") && !weaker.HasTag, "Only call a signal strongest when RSSI is available");
        ReceptionRow.RankSignals([snr, new("Hill", "hill", at, "", [], "")]);
        Check(!snr.HasTag, "Avoid ranking partial observations");
    }
}
