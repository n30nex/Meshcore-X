using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Localization;
using MC1.Windows;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;
using MeshCore;

internal static class WorkspaceChecks
{
    private const string Radio = "demo";

    public static void Seed(MeshApp core)
    {
        core.Settings.Update(s =>
        {
            s.ConnectOnLaunch = false;
            s.ShowMapPreviews = true;
            s.StartOnHome = true;
            s.BeaconRegion = null;
            s.BeaconRegionPrompted = true;
        });
        var db = core.Db;
        db.UpsertRadio(new() { Id = Radio, Name = "Maple Base", PublicKey = new byte[32], MaxContacts = 240 });
        db.UpsertChannel(new() { RadioId = Radio, Name = "#ykf", Idx = 2, Secret = ChannelSecrets.HashSecret("#ykf") });
        db.UpsertChannel(new() { RadioId = Radio, Name = "Public", Idx = 0, Secret = ChannelSecrets.PublicChannelSecret });
        var now = DateTimeOffset.UtcNow.AddMinutes(-3);
        byte[] relayKey = [0x42, .. new byte[31]];
        db.UpsertContact(new() { Id = "relay", RadioId = Radio, Name = "Cedar Hill", Type = (int)ContactType.Repeater,
            PublicKey = relayKey, LastHeard = now.ToUnixTimeMilliseconds(), Latitude = 43.46, Longitude = -80.51 });
        db.UpsertContact(new() { Id = "trail", RadioId = Radio, Name = "Pine Ridge", Type = (int)ContactType.Repeater,
            PublicKey = [0x34, ..new byte[31]], LastHeard = now.AddMinutes(-4).ToUnixTimeMilliseconds(), Latitude = 43.49, Longitude = -80.53 });
        for (int i = 0; i < 18; i++)
            db.SaveRxLog(new()
            {
                RadioId = Radio, ReceivedAt = now.AddMinutes(-i * 15).ToUnixTimeMilliseconds(), PayloadType = (int)PayloadType.Advert,
                PacketPayload = [..relayKey, (byte)i], RouteType = (int)RouteType.Flood, PathLength = i % 2, PathNodes = i % 2 == 0 ? [] : [0x34],
                Snr = -4 + i * 7 % 18, Rssi = -103 + i
            });
        var secret = ChannelSecrets.HashSecret("#ykf");
        int index = 0;
        foreach (var text in new[] { "Morning from the trail.", "How is the signal near the river?", "I can hear you from Waterloo.", "Good copy from the park." })
        {
            var stamp = (uint)now.AddMinutes(index++ - 4).ToUnixTimeSeconds();
            var sender = index % 2 == 0 ? "Blue Heron" : "Lake Station";
            db.SaveMessage(new() { RadioId = Radio, Id = $"m{index}", ChannelIndex = 2, Text = text, SenderName = sender,
                Timestamp = stamp, SortDate = stamp * 1000L, CreatedAt = stamp * 1000L, PathLength = 1, Snr = 4, IsRead = true });
            var body = ChannelCrypto.Encrypt(stamp, 0, sender + ": " + text, secret);
            for (int j = 0; j < index % 2 + 1; j++)
                db.SaveRxLog(new() { RadioId = Radio, ChannelIndex = 2, SenderTimestamp = stamp, ReceivedAt = stamp * 1000L + j * 100,
                    PayloadType = (int)PayloadType.GroupText, PacketPayload = [ChannelCrypto.ChannelHash(secret), ..body], PathLength = 1,
                    RouteType = (int)RouteType.Flood, PathNodes = [j == 0 ? (byte)0x42 : (byte)0x34], Snr = 6 - j, Rssi = -97 + j });
        }
        core.LoadOfflineRadio();
        core.Messages.AppIsForeground = true;
    }

    private static void CheckReceptionMap(Action<bool, string> check)
    {
        var at = DateTimeOffset.UnixEpoch;
        var local = new ReceptionRow("My radio", null, at, "", [], "");
        var beacon = new ReceptionRow("Hill", "hill", at, "", [], "");
        var unknown = new PropagationPoint("Unknown", null, null);
        var home = new PropagationPoint(local.Receiver, 43.46, -80.51);
        var relay = new PropagationPoint("Pine", 43.49, -80.53);
        var hill = new PropagationPoint(beacon.Receiver, 43.51, -80.56);
        var remote = new PropagationRoute(beacon.Receiver, at, [unknown, home, relay, hill]);
        var echo = new PropagationRoute(local.Receiver, at, [unknown, relay, home]);
        var (markers, lines) = ReceptionMiniMap.BuildPlot([remote, echo, remote], [beacon, local, beacon]);
        check(markers.Length == 3 && markers.Single(m => m.Kind == MapMarkerKind.Self).Label == home.Name &&
              markers.Single(m => m.Kind == MapMarkerKind.Repeater).Label == hill.Name,
            "Overlapping arrivals keep one marker per position and prioritize receivers over relays");
        check(lines.Length == 2 && lines.Single(l => l.Points.Contains(home.Location)).Color ==
              markers.Single(m => m.Kind == MapMarkerKind.Self).Color &&
              lines.Single(l => l.Points.Contains(hill.Location)).Color ==
              markers.Single(m => m.Kind == MapMarkerKind.Repeater).Color &&
              lines.All(l => l.Points.Count == 2 && l.Points.Contains(relay.Location)),
            "Duplicate and reversed links collapse while the local route retains its color");

        var partial = new PropagationRoute(beacon.Receiver, at, [unknown, home, unknown, relay, relay, hill]);
        var split = ReceptionMiniMap.BuildPlot([partial], [beacon]);
        check(split.Markers.Length == 3 && split.Lines.Length == 1 &&
              split.Lines[0].Points.Contains(relay.Location) && split.Lines[0].Points.Contains(hill.Location),
            "Missing and repeated hops leave only the known adjacent segment");
        var missing = new PropagationRoute(local.Receiver, at, [unknown, new(local.Receiver, 0, 0)]);
        var empty = ReceptionMiniMap.BuildPlot([missing], [local]);
        check(empty.Markers.Length == 0 && empty.Lines.Length == 0,
            "An unavailable GPS fix leaves the reception map empty");
        check(HopDiagram.Labels("Sender", local).SequenceEqual(["Sender", local.Receiver]),
            "Direct hop diagram connects just the sender and receiver");
        var replay = new PropagationViewModel("No GPS", [missing]);
        check(!replay.ShowMap && replay.Steps.Count == 2 && replay.Steps[0].Location == "" &&
              replay.Steps[1].Location.Contains(local.Clock), "Only observed receiver time appears in replay");
        var taps = MC1.Windows.Services.FieldChime.Tone(0, AlertCue.Mention);
        var ping = MC1.Windows.Services.FieldChime.Tone(0, AlertCue.Direct);
        var link = MC1.Windows.Services.FieldChime.Tone(0, AlertCue.Restored);
        check(taps.Length > link.Length && link.Length > ping.Length && ping.Length > 44,
            "Direct, restored and mention cues have distinct lengths");
    }

    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<string> capture)
    {
        void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Console.WriteLine("PASS " + name);
        }
        void Until(Func<bool> ready, string check, int seconds = 8)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (!ready() && DateTime.UtcNow < end) pump(35);
            Check(ready(), check);
        }
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            pump(100);
        }
        void Query(string text)
        {
            Press(Key.K, RawInputModifiers.Control);
            Check(main.Search.IsOpen && window.GetVisualDescendants().OfType<TextBox>()
                .Any(t => t.Name == "Query" && t.IsFocused), "Ctrl+K places focus in search");
            main.Search.Query = text;
            Until(() => main.Search.Selected != null, "Search " + text);
        }
        CheckReceptionMap(Check);
        BeaconProgressChecks.Run(pump, Check);
        PinchChecks.Run(Check);
        MessageTextChecks.Run(Check);
        HistoryChecks.Run();
        MapThemeChecks.Run(main.Map, Check);
        Reception15Checks.Run();
        RouteLabelChecks.Run();
        Check(main.CurrentPage == main.Home, "Home startup");
        Until(() => main.Home.Received == "4", "Home reflects offline radio");
        Check(main.Home.ShowMap && main.Home.Stations.Count > 0, "Local activity preview includes heard stations");
        var mobile = new MobileChecks(window, main, pump, Check, capture);
        mobile.Horizon();
        capture("home");
        HomeDashboardChecks.Run(window, main, pump, Check);
        MapThemeChecks.CheckHome(window, main.Map, pump, Check);
        Check(main.Home.Hours.Count == 24 && main.Home.Hours.Sum(h => h.Count) == 24 &&
              main.Home.Hours[^1].Count >= 6 && main.Home.Hours[0].Height == 0,
            "Home shows 24 hours of actual packet counts, including quiet hours");
        var graph = window.GetVisualDescendants().OfType<PacketHistogram>().Single(c => c.IsEffectivelyVisible);
        Check(graph.DescriptionAt(0) == main.Home.Hours[0].Description &&
              graph.DescriptionAt(graph.Bounds.Width - .1) == main.Home.Hours[^1].Description &&
              graph.DescriptionAt(graph.Bounds.Width) == null &&
              Avalonia.Automation.AutomationProperties.GetHelpText(graph)?.Contains(main.Home.Hours[0].Description) == true,
            "The single-pass packet graph exposes hourly values for pointers and assistive tools");
        SummaryChecks.Run(window, Check);
        main.Home.OpenLogCommand.Execute(null);
        Check(main.CurrentPage == main.Tools && main.Tools.Current == main.Tools.RxLog,
            "Home activity opens the packet log for the offline radio");
        main.Navigate(Page.Home);
        Until(() => main.Home.Received == "4", "Home resumes after checking the log");
        Until(() => main.Home.RecentChats.Any(row => row.Key == "ch:2"), "Home has a shortcut to the hashtag chat");
        var homeChat = main.Home.RecentChats.Single(row => row.Key == "ch:2");
        var ranked = HomeViewModel.PickChats([
            homeChat with { Key = "muted", IsMuted = true, Unread = 3 },
            homeChat with { Key = "old", SortKey = 1 },
            homeChat with { Key = "new", SortKey = 50 },
            homeChat with { Key = "read", SortKey = 40 },
            homeChat with { Key = "unread", SortKey = 10, Unread = 1 },
            homeChat with { Key = "empty", SortKey = 0 },
            homeChat with { Key = "mention", SortKey = 20, Mentions = 1 }]);
        Check(ranked.Select(c => c.Key).SequenceEqual(["mention", "unread", "new", "read"]),
            "Home puts unread chats first, skips muted and empty ones and caps the list at four");
        var queue = HomeViewModel.UnreadQueue([
            homeChat with { Key = "muted", IsMuted = true, Mentions = 3 },
            homeChat with { Key = "channel", Unread = 2, SortKey = 90 },
            homeChat with { Key = "recent", Unread = 0, SortKey = 100 },
            homeChat with { Key = "direct", Kind = ChatFilter.Direct, Unread = 1, SortKey = 8 },
            homeChat with { Key = "mention", Mentions = 1, Unread = 1, SortKey = 1 },
            homeChat with { Key = "older", Unread = 1, SortKey = 7 }]);
        Check(queue.Select(c => c.Key).SequenceEqual(["mention", "direct", "channel", "older"]),
            "Catch up prioritizes mentions and DMs, then newest unread chats, without muted or read chats");
        main.Home.OpenChatCommand.Execute(homeChat);
        Until(() => main.CurrentPage == main.Chats && main.Chats.Active?.Key == "ch:2", "Home opens the exact conversation");
        main.Navigate(Page.Home);
        Until(() => main.Home.Received == "4", "Home resumes after opening chat");
        Query("Cedar");
        capture("search");
        Press(Key.Enter);
        Until(() => main.Contacts.Detail is { Samples.Count: 18, RecentPaths.Count: 3 }, "Contact history and recent paths");
        Check(main.Contacts.Detail is { HasLocation: true, Beacon.Opened: false }, "Location shown without automatic public key lookup");
        capture("contact");
        ContactProfileChecks.Run(main, Check);
        mobile.Contact();
        Query("Waterloo");
        Press(Key.Enter);
        Check(main.Chats.Active?.Key == "ch:2", "Selected message thread");
        Check(AppHost.Core.Db.GetBeaconChatLocal(AppHost.Core.Db.GetMessage("m3")!)?.Receptions.Count == 2, "Fixture contains exact local matches");
        Until(() => main.Chats.Active is { Key: "ch:2" } thread && thread.Messages.Any(m => m.Id == "m3" && m.ShowReceptionBadge), "Message result opens hashtag chat");
        var chat = main.Chats.Active!;
        var match = chat.Messages.Single(m => m.Id == "m3");
        Check(match.IsHighlighted, "Message result highlighted");
        var bubble = window.GetVisualDescendants().OfType<MessageText>().Single(t => t.DataContext == match);
        var spot = bubble.TranslatePoint(new Point(8, 8), window)!.Value;
        window.MouseMove(spot);
        window.MouseDown(spot, MouseButton.Left);
        window.MouseUp(spot, MouseButton.Left);
        Until(() => chat.Reception is { Busy: false, Timeline.Count: 2 } && chat.InspectionOpen, "Two local paths in inspector");
        Check(chat.Reception is { LocalCount: 2, BeaconCount: 0 } localPanel &&
              localPanel.LocalLabel == L.T("1 repeat") &&
              localPanel.ReceptionSummary.Contains(L.T("Heard twice here")),
            "Click on message body opens the local summary");
        capture("inspector");
        var packet = AppHost.Core.Db.GetBeaconChatLocal(match.Record!)!;
        var first = packet.Receptions.Min(r => r.ReceivedAt);
        using var http = new HttpClient(new ObserverFixture(packet, first.ToUnixTimeMilliseconds()));
        var reception = chat.Reception = new MessageReceptionViewModel(match, packet,
            new(packet.PacketHash, 2, first, first.AddSeconds(1)), new BeaconService("YKF", http));
        match.ReceptionBadge = new("2 Beacon stations", "Simulated Beacon stations", Matched: true, Count: 2);
        chat.BeaconStatus = "Demo reports";
        var loading = reception.LoadAsync(default);
        Until(() => loading.IsCompleted, "Message and observer positions loaded");
        loading.GetAwaiter().GetResult();
        Check(reception is { BeaconCount: 2, LocalCount: 2, Timeline.Count: 5, Status: "" }
            && reception.Timeline[0].Receiver.StartsWith("Oak Park") && reception.Timeline[1].Local
            && reception.Timeline[3].Route == "Cedar Hill → Pine Ridge" && reception.Timeline[4].Local == false,
            "Multiple reports by one station keep each path in order, count one station");
        Check(reception.ReceptionSummary.Contains(L.F("{0} on Beacon ({1})", 2, "YKF")) &&
            !string.IsNullOrWhiteSpace(reception.BeaconChecked), "Beacon evidence includes the region, count and check time");
        var plot = ReceptionMiniMap.BuildPlot(reception.BuildRoutes(), reception.Timeline);
        Check(plot.Markers.Length == 4 && plot.Lines.Length == 4, "Mini map includes every located relay and station");
        pump(150);
        Check(window.GetVisualDescendants().OfType<ReceptionMiniMap>().Single().Bounds.Height >= 150,
            "Message map is visible without switching tabs");
        capture("reception");
        IEnumerable<ContentControl> Expanded() => window.GetVisualDescendants().OfType<ContentControl>()
            .Where(c => c.Classes.Contains("route") && c.IsEffectivelyVisible);
        Check(!Expanded().Any(), "The timeline starts collapsed");
        foreach (var arrival in reception.Timeline)
        {
            reception.FocusArrivalCommand.Execute(arrival);
            pump(70);
            Check(reception.Selected == arrival && arrival.Highlighted && reception.Timeline.Count(row => row.Highlighted) == 1,
                "Every local and Beacon path can be selected individually");
            var panel = Expanded().Single();
            var links = panel.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Classes.Contains("relayLinks"));
            Check(panel.Content == arrival && links.Items.Cast<ReceptionHop>().SequenceEqual(arrival.Hops),
                "The selected route shows its own hops in order, including direct paths");
        }
        reception.ShowAllCommand.Execute(null);
        pump(80);
        var firstButton = window.GetVisualDescendants().OfType<Button>().Single(b =>
            b.DataContext == reception.Timeline[0] && b.Classes.Contains("row"));
        var firstSpot = firstButton.TranslatePoint(new Point(12, 12), window)!.Value;
        window.MouseMove(firstSpot);
        window.MouseDown(firstSpot, MouseButton.Left);
        window.MouseUp(firstSpot, MouseButton.Left);
        Until(() => reception.Selected == reception.Timeline[0] && Expanded().Any(), "Tap a timeline entry to reveal its route");
        pump(120);
        capture("route");
        reception.ShowAllCommand.Execute(null);
        pump(70);
        Check(!Expanded().Any(), "Show all collapses the individual route");
        window.Width = 720;
        window.Height = 540;
        capture("narrow");
        Reception15Checks.CheckRefresh(window, chat, reception, match, packet, http, pump);
        mobile.Thread();
        window.Width = 1280;
        window.Height = 820;
        pump(120);
        Query("Quiet hours");
        Press(Key.Enter);
        Check(main.CurrentPage == main.Settings && main.Settings.RequestedSettingId == "QuietHours", "Direct settings navigation");
        capture("notifications");
        var alertPrefs = AppHost.Core.Settings.Current;
        var beforePause = AppHost.Core.Messages.TotalUnread();
        main.Settings.PauseAlertsCommand.Execute(null);
        Check(alertPrefs.PauseAlertsUntil > DateTimeOffset.Now.AddMinutes(59) && !alertPrefs.AllowsAlerts(),
            "One-hour pause holds alerts");
        main.Settings.PauseAlertsCommand.Execute(null);
        Check(alertPrefs.PauseAlertsUntil == null && beforePause == AppHost.Core.Messages.TotalUnread(),
            "Resuming alerts leaves unread state alone");
        var oldRead = AppHost.GetAutoStart;
        var oldWrite = AppHost.SetAutoStart;
        try
        {
            // Simulate sign-in preferences without touching this machine's startup settings.
            bool signIn = false;
            int writes = 0;
            AppHost.GetAutoStart = () => signIn;
            AppHost.SetAutoStart = value => { signIn = value; writes++; };
            main.Settings.OnShown();
            Check(main.Settings.CanAutoStart && writes == 0 && !main.Settings.StartWithWindows,
                "Opening startup settings never opts a user in");
            main.Settings.StartWithWindows = true;
            Check(signIn && writes == 1 && AppHost.Core.Settings.Current.StartWithWindows,
                "Sign-in preference is read back before saving");
            main.Settings.StartWithWindows = false;
            Check(!signIn && writes == 2 && !AppHost.Core.Settings.Current.StartWithWindows, "Sign-in can be disabled");
            AppHost.SetAutoStart = _ => { };
            main.Settings.StartWithWindows = true;
            Check(!main.Settings.StartWithWindows && !AppHost.Core.Settings.Current.StartWithWindows,
                "A blocked startup change is not shown as enabled");
        }
        finally
        {
            AppHost.GetAutoStart = oldRead;
            AppHost.SetAutoStart = oldWrite;
        }
        Query("Advanced mode");
        Press(Key.Enter);
        capture("appearance");
        mobile.Settings();
        InterfaceScaleChecks.Run(window, main, pump, Check);
        Press(Key.K, RawInputModifiers.Control);
        Press(Key.Down);
        Check(main.Search.Selected == main.Search.Results[1], "Arrow selection");
        Press(Key.Escape);
        Check(!main.Search.IsOpen && main.CurrentPage == main.Settings && main.Search.Results.Count == 0, "Escape clears transient results");
        Press(Key.D3, RawInputModifiers.Control);
        var map = main.Map;
        map.ShowLive = map.ShowHeat = true;
        Until(() => map.HeatPoints.Count > 0 && map.RouteChoices.Count >= 2, "Combined heat and live layers");
        map.FitLayersCommand.Execute(null);
        capture("map");
        MapPresetChecks.Run(main, pump, Check);
        ChatReadingChecks.Run(window, main, Check, minimumRows: 1);
        Press(Key.D0, RawInputModifiers.Control);
        Check(main.CurrentPage == main.Home, "Keyboard Home navigation");
        window.SavePlacement();
        Check(AppHost.Core.Settings.Current.WindowWidth == 1280, "Window placement persisted");
        main.ShowToastFor("Public", "One", null, "a");
        main.ShowToastFor("#test", "Other", null, "b");
        main.ShowToastFor("Public", "Two", null, "a");
        Check(main.Toasts.Count == 2 && main.Toasts[0].Body == "Other" && main.Toasts[1].Body == "Two",
            "A follow-up replaces just the matching chat banner");
        for (var i = 0; i < 8; i++) main.ShowToast("Burst", i.ToString());
        Check(main.Toasts.Count == 2 && main.Toasts[0].Body == "6", "Burst leaves two newest alerts");
        var motion = AppHost.SystemAnimationsEnabled;
        try
        {
            AppHost.SystemAnimationsEnabled = () => true;
            var clicks = 0;
            Action onClick = () => clicks++;
            main.ShowToast("Repeated", "Same", onClick);
            main.ShowToast("Repeated", "Same", onClick);
            var firstToast = main.Toasts[0];
            var secondToast = main.Toasts[1];
            pump(250);
            Check(!firstToast.Equals(secondToast) && firstToast.Opacity == 1 && secondToast.Opacity == 1 &&
                window.GetVisualDescendants().OfType<Border>().Any(t => t.DataContext == firstToast && t.Transitions?.Count == 1),
                "Identical alerts have independent lifetimes and an opacity transition");
            main.DismissToast(secondToast, activate: true);
            main.DismissToast(secondToast, activate: true);
            Check(clicks == 1 && secondToast.Closing && secondToast.Opacity == 0 && main.Toasts.Contains(secondToast),
                "A tapped alert opens once and fades before removal");
            Until(() => main.Toasts.Count == 1 && main.Toasts[0] == firstToast, "Only the fading notification expires");
            main.DismissToast(firstToast);
            Until(() => main.Toasts.Count == 0, "Automatic dismissal also fades without activating");
            AppHost.SystemAnimationsEnabled = () => false;
            main.ShowToast("Paused", "Reduced motion");
            var still = main.Toasts.Single();
            main.DismissToast(still);
            Check(still.Opacity == 1 && main.Toasts.Count == 0 && clicks == 1, "Reduced motion skips both fades");
        }
        finally { AppHost.SystemAnimationsEnabled = motion; }
        var core = AppHost.Core;
        core.Db.UpsertRadio(new() { Id = "empty", Name = "Second radio", PublicKey = [0x12, ..new byte[31]] });
        core.SetOfflineRadio("empty");
        main.Navigate(Page.Map);
        Check(core.RadioId == "empty" && map.RouteChoices.Count == 0 && map.SelectedRoute is null && !map.HasRecentRoute,
            "Changing radios while Map is hidden clears the path before refresh");
        var history = new ArchivedDmsViewModel(core.Db, Radio);
        Check(history.Threads.Any(t => t.Title.StartsWith("#ykf") && t.Messages.Any(m => m.Text == "Morning from the trail."))
            && core.RadioId == "empty", "Read saved conversations without switching the active radio");
        Check(new ArchivedDmsViewModel(core.Db, "empty").Selected is null, "Empty radio has no shared messages");
        core.Db.UpsertChannel(new() { RadioId = "empty", Name = "#ykf", Idx = 2, Secret = ChannelSecrets.HashSecret("#ykf") });
        core.Db.SaveMessage(new() { RadioId = "empty", Id = "second", ChannelIndex = 2, Text = "Second radio only" });
        var second = new ArchivedDmsViewModel(core.Db, "empty");
        Check(second.Threads.Single().Messages.Single().Text == "Second radio only"
            && new ArchivedDmsViewModel(core.Db, Radio).Threads.All(t => t.Messages.All(m => m.Text != "Second radio only")),
            "Saved history isolates the same channel slot across identities");
        Check(core.Db.GetMessage("second")?.IsRead == false, "Reading history preserves unread flags");
        main.Navigate(Page.Home);
        Until(() => main.Home.RecentChats.All(c => c.Title != homeChat.Title || !ReferenceEquals(c, homeChat)),
            "Changing the radio clears stale Home items");
        main.Home.OpenChatCommand.Execute(homeChat);
        Check(main.CurrentPage == main.Home, "A stale Home shortcut cannot open another radio's chat");
        core.SetOfflineRadio(Radio);
        main.Navigate(Page.Map);
        Until(() => map.RouteChoices.Count >= 2 && map.SelectedRoute != null,
            "Returning to the original radio reloads recent paths");
        main.Navigate(Page.Home);
        BluetoothScanChecks.Run(Check);
        BluetoothChecks.Run(Check);
        var target = new ConnectionTarget(ConnectionKind.Simulator, "demo", "Demo radio");
        var connect = core.ConnectAsync(target);
        Until(() => connect.IsCompletedSuccessfully && main.IsConnected && core.LastSyncRadioId == core.RadioId,
            "Simulated radio connected and synced", seconds: 20);
        ChatNavigationChecks.CheckComposerSend(window, main, Check);
        var disconnect = core.DisconnectAsync();
        Until(() => disconnect.IsCompletedSuccessfully && main.CanReconnect, "Reconnect button ready");
        Check(core.ReconnectTarget == target, "Reconnect target matches selected radio");
        main.ReconnectCommand.Execute(null);
        Until(() => main.IsConnected && core.IsReady, "One-click reconnect using simulator");
        // Exercise the actual Radio command and the protocol on the isolated demo radio.
        var session = core.Session!;
        var ahead = session.SetTimeAsync(DateTimeOffset.UtcNow.AddMinutes(2));
        Until(() => ahead.IsCompletedSuccessfully, "Simulated clock advanced for drift test");
        var checkAhead = main.Radio.SyncClockCommand.ExecuteAsync(null);
        Until(() => checkAhead.IsCompletedSuccessfully && !string.IsNullOrEmpty(main.Radio.ClockNotice),
            "Radio explains forward-only sync when the companion is ahead");
        Check(!main.Radio.CanReviewClock, "No contact repair on an unverified firmware");
        void OpenWithoutBuzzerProbe()
        {
            var active = core.Session!;
            int commands = 0;
            void CountCommands(bool outgoing, byte[] frame)
            {
                if (outgoing && frame.Length > 0 && frame[0] == (byte)CommandCode.RunCliCommand)
                    Interlocked.Increment(ref commands);
            }
            active.FrameTraced += CountCommands;
            try { main.ToggleConnectionCommand.Execute(null); }
            finally { active.FrameTraced -= CountCommands; }
            Check(commands == 0 && main.BuzzerAvailable && !main.BuzzerBusy && main.BuzzerAction == L.T("Check"),
                "Opening connection settings offers a manual capability check without sending commands");
        }
        OpenWithoutBuzzerProbe();
        var unsupported = main.ChangeBuzzerCommand.ExecuteAsync(null);
        Until(() => unsupported.IsCompletedSuccessfully && !main.BuzzerAvailable,
            "A companion without a buzzer setting offers no change controls");
        main.CloseConnection();
        var stillAhead = session.GetTimeAsync();
        Until(() => stillAhead.IsCompletedSuccessfully && stillAhead.Result > DateTimeOffset.UtcNow.AddMinutes(1),
            "Sync leaves the ahead clock alone");
        var behind = session.SetTimeAsync(DateTimeOffset.UtcNow.AddMinutes(-2));
        Until(() => behind.IsCompletedSuccessfully, "Simulated clock moved behind for drift test");
        var checkBehind = main.Radio.SyncClockCommand.ExecuteAsync(null);
        Until(() => checkBehind.IsCompletedSuccessfully && !string.IsNullOrEmpty(main.Radio.Message),
            "Radio reports the result of the forward correction");
        var verifiedClock = session.GetTimeAsync();
        Until(() => verifiedClock.IsCompletedSuccessfully &&
            new RadioClockResult(0, (long)(verifiedClock.Result - DateTimeOffset.UtcNow).TotalSeconds, false).WithinTolerance,
            "The simulated radio confirms the clock correction in any language");
        Check(main.Radio.ClockNotice == null, "Successful sync clears the clock warning");
        var stop = core.DisconnectAsync();
        Until(() => stop.IsCompletedSuccessfully && !main.IsConnected, "Simulator disconnected");
        var clockRadio = new MC1.Core.Simulation.SimulatedRadio(seed: 8, chatter: false);
        clockRadio.SeedClockForTest(350, 59, 300380);
        core.SimulatorFactory = () => clockRadio;
        var startClock = core.ConnectAsync(target);
        Until(() => startClock.IsCompletedSuccessfully && main.Radio.CanReviewClock && main.Radio.ClockNotice != null,
            "A new profile offers clock review without needing saved chats");
        main.Navigate(Page.Home);
        Until(() => window.GetVisualDescendants().OfType<Button>().Any(b =>
            b.Command == main.SyncPanelClockCommand && b.IsEffectivelyVisible && b.IsEnabled),
            "Home offers a direct clock review without automatically restarting the radio");
        main.Navigate(Page.Radio);
        Check(main.Radio.Message == null, "No stale clock status from a previous connection");
        main.Toasts.Clear();
        capture("clock-review");
        Check(window.GetVisualDescendants().OfType<Button>().Any(b => b.Command == main.Radio.ReviewClockCommand &&
            b.IsEffectivelyVisible && b.IsEnabled), "Clock review is visible on the Radio page");
        Check(clockRadio.LastContactUpdateLength == 0, "Opening clock review page sends no contact writes");
        OpenWithoutBuzzerProbe();
        var readBuzzer = main.ChangeBuzzerCommand.ExecuteAsync(null);
        Until(() => readBuzzer.IsCompletedSuccessfully && main.BuzzerAvailable && !main.BuzzerBusy &&
            main.BuzzerAction == L.T("Mute"), "Read the reported buzzer state on request");
        Check(clockRadio.BuzzerWrites == 0, "The explicit buzzer check is read-only");
        capture("connection");
        clockRadio.BuzzerMuted = true;
        var refresh = main.ChangeBuzzerCommand.ExecuteAsync(null);
        Until(() => refresh.IsCompletedSuccessfully && main.BuzzerAction == L.T("Unmute"), "Refresh after hardware button press");
        Check(clockRadio.BuzzerWrites == 0, "Do not act on stale buzzer settings");
        foreach (var action in new[] { "Mute", "Unmute", "Mute" })
        {
            var change = main.ChangeBuzzerCommand.ExecuteAsync(null);
            Until(() => change.IsCompletedSuccessfully && main.BuzzerAction == L.T(action), "Buzzer verified after change");
            Check(clockRadio.BuzzerMuted == (action == "Unmute"), "Buzzer control reflects radio readback");
        }
        Check(clockRadio.BuzzerWrites == 3, "One write per explicit change");
        Press(Key.Escape);
        Check(!main.ConnectionOpen && !main.BuzzerAvailable, "Escape closes connection controls");
        var endClock = core.DisconnectAsync();
        Until(() => endClock.IsCompletedSuccessfully && !main.Radio.CanReviewClock && main.Radio.ClockNotice == null,
            "Disconnect clears the clock banner");
        main.Navigate(Page.Home);
        core.SetOfflineRadio(Radio);
        Until(() => main.SyncAge == L.T("No sync yet") && !main.CanReconnect, "Selected radio owns sync time and reconnect target");
        IdlePageChecks.Run(main, pump, Check);
        NetworkExplorerChecks.Run(window, main, pump, Check);
        capture("network");
        main.Navigate(Page.Home);
        main.Chats.CloseActive();
        core.SetOfflineRadio(Radio);
        core.Db.ClearChannelUnread(Radio, 0);
        core.Db.ClearChannelUnread(Radio, 2);
        foreach (int slot in new[] { 2, 0 })
        {
            var now = DateTimeOffset.UtcNow;
            core.Db.SaveMessage(new() { RadioId = Radio, ChannelIndex = slot, Id = "catch" + slot, Text = "Catch up",
                Timestamp = (uint)now.ToUnixTimeSeconds(), SortDate = now.ToUnixTimeMilliseconds(),
                CreatedAt = now.ToUnixTimeMilliseconds(), IsRead = false, SenderName = "Trail" });
            core.Db.IncrementChannelUnread(Radio, slot, slot == 2);
        }
        main.Chats.Reload();
        Until(() => main.Home.CatchingUp && main.Home.RecentChats.FirstOrDefault()?.Key == "ch:2",
            "Home puts an older mention above a newer public message");
        main.Home.SwitchChatCardCommand.Execute(null);
        Check(!main.Home.CatchingUp && core.Messages.UnreadCount("ch:0") == 1 && core.Messages.UnreadCount("ch:2") == 1,
            "Switching from Catch up to Recent leaves both conversations unread");
        main.Home.SwitchChatCardCommand.Execute(null);
        capture("catch-up");
        main.Home.OpenChatCommand.Execute(main.Home.RecentChats.First());
        Until(() => main.CurrentPage == main.Chats && main.Chats.Active?.Key == "ch:2" && core.Messages.UnreadCount("ch:0") == 1,
            "Catch up opens the mentioned thread and preserves the other unread");
        foreach (var expected in new[] { "ch:2", "ch:0" })
        {
            pump(150);
            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(s => s.Name == "Scroller" && s.IsEffectivelyVisible);
            scroller.ScrollToEnd();
            Until(() => main.Chats.Active is { ShowCatchUp: true } active && active.Key == expected,
                "End of thread offers the next step");
            main.Chats.Active!.NextUnreadCommand.Execute(null);
        }
        Until(() => main.CurrentPage == main.Home && core.Messages.UnreadCount("ch:0") == 0 &&
            core.Messages.UnreadCount("ch:2") == 0, "Completing Catch up returns to Home");
    }
}
