using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Core.Maps;
using MC1.Core.Models;
using MC1.Windows.Services;
using MeshCore;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class CartoChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<string> shot)
    {
        int count = 0;
        CheckSnapshotAsync().GetAwaiter().GetResult();
        CheckEventStreamAsync().GetAwaiter().GetResult();
        CheckHistoryLifetime(Check);
        Check(CartoSurface.StaticMini(true, false, false, 0) &&
              !CartoSurface.StaticMini(false, false, false, 0) &&
              !CartoSurface.StaticMini(true, true, false, 0) &&
              !CartoSurface.StaticMini(true, false, true, 0) &&
              !CartoSurface.StaticMini(true, false, false, 1),
            "Only a static low-power mini map can skip live traffic");
        Check(!CartoSurface.NeedsClock(false, false, 0, false, 0) &&
              CartoSurface.NeedsClock(false, false, 0, true, 0) &&
              CartoSurface.NeedsClock(false, false, 0, false, 1) &&
              CartoSurface.NeedsClock(false, false, 1, false, 0) &&
              CartoSurface.NeedsClock(true, false, 0, false, 0) &&
              CartoSurface.NeedsClock(false, true, 0, false, 0),
            "Idle mini sleeps between packets while trails, changes, history and playback can wake");
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            count++;
        }
        T Find<T>(string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        static bool Near(double a, double b) => Math.Abs(a - b) < 0.00001;
        static bool Centred(CartoSurface map, double lat, double lon) =>
            Near(map.CenterLatitude, lat) && Near(map.CenterLongitude, lon);
        void CheckTools(CartoSurface map, string card)
        {
            var view = map.FindAncestorOfType<CartoMiniView>()!;
            var tools = view.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "MiniTools");
            var reachable = SummaryChecks.Navigation(window, Check);
            var actions = tools.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            Check(actions.Count == 6 && actions.All(reachable.Contains) &&
                  reachable.Contains(view.FindControl<Border>("Gestures")!),
                $"{card} exposes map gestures and all six CartoMini buttons");
            var bottom = map.TranslatePoint(new Point(0, map.Bounds.Height), tools);
            Check(tools.IsEffectivelyVisible && tools.Bounds.Height > 0 && map.Bounds.Height > 0 &&
                bottom is { Y: <= 0.5 }, $"{card} toolbar below map");
        }
        static AppSettings Reload() => new SettingsStore(AppPaths.Settings).Current;
        var shell = window.GetVisualDescendants().OfType<ShellView>().Single();
        var vm = main.Carto;
        var settings = AppHost.Core.Settings;
        Check(!vm.ShowHome && !vm.ShowChats && !vm.Wallpaper, "No map without a region");
        CheckSignalAndCache(Check);
        CheckTraffic(Check);
        settings.Update(s => s.BeaconRegion = "ykf");
        pump(120);
        Check(CartoViewModel.Available && main.Settings.HasCarto, "Carto available on public builds");
        // A native WebView2 window covers overlay-based drop-downs. Test all six
        // inline controls without opening a browser or fetching network data.
        var bar = new CartoLiveView();
        var options = bar.FindControl<StackPanel>("Routes")!;
        var buttons = options.Children.OfType<Button>().ToArray();
        Check(buttons.Length == 6 && !options.IsEnabled, "Route controls wait for the map");
        options.IsEnabled = true;
        foreach (int i in new[] { 1, 2, 3, 4, 5, 0 })
        {
            buttons[i].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(bar.RouteIndex == i && buttons[i].Classes.Contains("selected") &&
                buttons.Count(b => b.Classes.Contains("selected")) == 1, "Inline CartoLite route window");
        }
        Check(vm.Region == "YKF" && vm.Latitude is > 43 and < 44 && vm.Longitude is > -81 and < -80, "Public centre");
        Check(vm.ShowHome && Find<CartoMiniView>("HomeMini").IsEffectivelyVisible, "Home card");
        Check(!Find<MapControl>("RecentActivityMap").IsEffectivelyVisible && !vm.Wallpaper, "One foreground card");
        var mini = Find<CartoMiniView>("HomeMini").GetVisualDescendants().OfType<CartoSurface>().Single();
        Check(mini.Region == "YKF" && mini.LayerId == main.Map.LayerId, "Region and map style");
        CheckTools(mini, "Home");
        Check(Centred(mini, 43.46, -80.48), "YKF defaults to Kitchener and Waterloo");
        foreach (int i in new[] { 1, 2, 3, 0, 2 })
        {
            vm.RouteIndex = i;
            pump(45);
            Check(mini.Hours == new[] { 0, 1, 6, 24 }[i] && settings.Current.CartoRouteHours == mini.Hours, "Routes");
        }
        vm.Paused = true;
        main.Settings.BackgroundIndex = (int)WorkspaceBackdrop.Carto;
        pump(80);
        var wall = Find<CartoSurface>("CartoBackground");
        Check(wall.IsEffectivelyVisible && !wall.IsHitTestVisible && wall.Paused && mini.Paused, "Silent wallpaper");
        var homeZoom = mini.Zoom;
        var center = mini.TranslatePoint(new Point(mini.Bounds.Width / 2, mini.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseWheel(center, new Vector(0, 2.5));
        pump(400);
        Check(Reload().CartoMiniViews?["YKF"]?.ZoomOffset is > .99 and < 1.01, "Scroll wheel saves after settling");
        pump(60);
        Check(Near(mini.Zoom, homeZoom + 1) && Centred(mini, 43.46, -80.48), "Zoom around centre");
        window.MouseDown(center, MouseButton.Left);
        var end = center + new Point(36, 18);
        window.MouseMove(end);
        pump(40);
        Check(mini.CenterLongitude < -80.48 && mini.CenterLatitude > 43.46, "Pan follows the pointer");
        Check(Reload().CartoMiniViews?["YKF"] is { } before && Near(before.Longitude, -80.48),
            "Do not persist intermediate drag positions");
        window.MouseUp(end, MouseButton.Left);
        pump(60);
        var saved = Reload().CartoMiniViews?["YKF"] ?? throw new InvalidOperationException("Missing YKF view");
        Check(Centred(mini, saved.Latitude, saved.Longitude) && Near(saved.ZoomOffset, 1), "Saved centre and relative zoom");
        Check(Centred(wall, vm.Latitude, vm.Longitude) && !Centred(wall, saved.Latitude, saved.Longitude),
            "Wallpaper stays on the published region centre");
        vm.Paused = false;
        var history = mini.FindAncestorOfType<CartoMiniView>()!.GetVisualDescendants().OfType<Button>()
            .Single(b => b.Name == "HistoryButton");
        var flyout = (Flyout)history.Flyout!;
        flyout.ShowAt(history);
        pump(120);
        Check(flyout.Content is ListBox { ItemCount: 4, SelectedIndex: 2 }, "History menu shows four intervals and current setting");
        var choices = (ListBox)flyout.Content!;
        choices.SelectedIndex = 3;
        pump(50);
        Check(mini.Hours == 24 && Reload().CartoRouteHours == 24, "Menu saves the selected history");
        choices.SelectedIndex = 2;
        pump(50);
        flyout.Hide();
        shot("carto-home");
        main.Settings.CartoHome = false;
        pump(120);
        Check(!vm.ShowHome && !mini.IsEffectivelyVisible, "Return to Local activity");
        window.Width = 1280;
        window.Height = 900;
        main.Navigate(Page.Chats);
        pump(150);
        var chatMini = Find<Border>("ChatMini");
        var chatMap = chatMini.GetVisualDescendants().OfType<CartoSurface>().Single();
        Check(chatMini.IsEffectivelyVisible && chatMap.Hours == 6,
            "Shared route setting in spare space");
        Check(vm.Wallpaper && !wall.IsEffectivelyVisible && chatMap.IsEffectivelyVisible && chatMap.ClipToBounds &&
              chatMap.FindAncestorOfType<CartoMiniView>()!.ClipToBounds,
            "Chat hides the independent wallpaper while retaining a clipped CartoMini");
        CheckTools(chatMap, "Chats");
        var tiles = chatMap.GetVisualDescendants().OfType<MapControl>().Single();
        Check(tiles.VisibleTileCount > 0, "Chat mini map reserves its visible tiles");
        main.Navigate(Page.Home);
        pump(180);
        Check(!tiles.IsEffectivelyVisible && tiles.VisibleTileCount == 0,
            $"Hidden chats release their tile reservation (visible={tiles.IsEffectivelyVisible}, tiles={tiles.VisibleTileCount})");
        main.Navigate(Page.Chats);
        pump(180);
        Check(tiles.VisibleTileCount > 0, "Returning to chats repaints the existing mini map");
        Check(Centred(chatMap, saved.Latitude, saved.Longitude), "Chats inherits the Home view");
        var chatZoom = chatMap.Zoom;
        settings.Update(s => s.BeaconRegion = "YOW");
        pump(80);
        Check(chatMap.Region == "YOW" && Centred(chatMap, vm.Latitude, vm.Longitude), "New region starts independently");
        chatMap.ZoomBy(1);
        chatMap.SaveView();
        settings.Update(s => s.BeaconRegion = "YKF");
        pump(80);
        Check(Centred(chatMap, saved.Latitude, saved.Longitude) && Near(chatMap.Zoom, chatZoom),
            "Switching regions restores the saved view");
        shot("carto-chats");
        shell.OpenCarto();
        pump(100);
        Check(shell.CartoOpen && !vm.Active && !chatMini.IsEffectivelyVisible && !wall.IsEffectivelyVisible, "Only full view");
        var full = shell.GetVisualDescendants().OfType<CartoExpandedView>().Single();
        var surface = full.GetVisualDescendants().OfType<CartoSurface>().Single();
        var ranges = full.FindControl<StackPanel>("Ranges")!.Children.OfType<Button>().ToArray();
        Check(surface.Active && ranges.Length == 4, "Active native full map");
        void Press(string id) => full.FindControl<Button>(id)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Press("LayersButton");
        Check(full.FindControl<StackPanel>("LayerPanel")!.IsEffectivelyVisible, "Native tools open in the shared host");
        var lengths = full.FindControl<StackPanel>("Lengths")!.Children.OfType<Button>().ToArray();
        lengths[2].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(surface.Persistence == 4 && Reload().CartoTrailSeconds == 4, "Trail persistence saved");
        full.FindControl<CheckBox>("Night")!.IsChecked = true;
        Check(surface.ShowNight && Reload().CartoNight, "Day and night setting saved");
        Press("PlacesButton");
        full.FindControl<TextBox>("NewPlace")!.Text = "Field test";
        Press("SavePlace");
        Check(Reload().CartoPlaces?.ContainsKey("Field test") == true, "Saved a separate, named Carto camera");
        Press("Star");
        Check(Reload().CartoFavourites?.Contains("YKF") == true, "Saved region without changing Beacon");
        Press("CloseInspector");
        Press("ReplayButton");
        var periods = full.FindControl<StackPanel>("Windows")!.Children.OfType<Button>().ToArray();
        periods[3].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(surface.Follow && surface.ReplayHours == 168, "Week playback uses private RX data");
        surface.Seek(.35);
        Check(!surface.Playing && Near(surface.Position, .35), "A seek holds the selected playback position");
        Press("ReturnLive");
        Press("FilterButton");
        Check(full.FindControl<WrapPanel>("ColourKey")!.Children.Count == 5, "One legend item per packet type");
        full.FindControl<CheckBox>("Follow")!.IsChecked = false;
        full.FindControl<ComboBox>("Traffic")!.SelectedIndex = 1;
        Check(!surface.Follow && surface.HasFilters && surface.ReplayHours == 0, "Filter live regional messages");
        Press("ClearButton");
        Press("CloseInspector");
        Check(!surface.HasFilters, "Clear map filters");
        shot("carto-monitor");
        foreach (var i in new[] { 0, 3, 1, 2 })
        {
            ranges[i].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            pump(60);
            Check(surface.Hours == new[] { 0, 1, 6, 24 }[i] && vm.RouteIndex == i, "Native route window");
        }
        shell.CartoEscape();
        pump(90);
        Check(!shell.CartoOpen && vm.Active && main.IsChatsShown && chatMini.IsEffectivelyVisible, "Return to Chats");
        Check(Centred(chatMap, saved.Latitude, saved.Longitude) && Near(chatMap.Zoom, chatZoom), "Full map preserves the mini view");
        chatMap.ResetView();
        chatMap.SaveView();
        pump(60);
        Check(Centred(chatMap, 43.46, -80.48) && chatMap.Zoom < chatZoom, "Reset the Chats view");
        Check(Reload().CartoMiniViews is { Count: 1 } views && views.ContainsKey("YOW"), "Reset only the active region");
        main.Settings.CartoChats = false;
        pump(80);
        Check(!chatMini.IsVisible, "Chat card preference");
        main.Settings.CartoChats = true;
        window.Width = 680;
        pump(120);
        Check(!chatMini.IsVisible && !wall.IsEffectivelyVisible, "Compact chats keep the transcript clear");
        window.Width = 1250;
        main.Navigate(Page.Map);
        pump(120);
        Check(wall.IsEffectivelyVisible, "Wallpaper resumes outside Chats");
        Check(Find<Button>("LiveCarto").IsEffectivelyVisible, "Map option");
        var layer = main.Map.LayerId;
        shell.OpenCarto();
        pump(90);
        Check(shell.CartoOpen, "Full view from Map");
        main.Navigate(Page.Home);
        pump(90);
        Check(!shell.CartoOpen && main.Map.LayerId == layer, "Navigation closes full view and preserves layer");
        settings.Update(s => s.BeaconRegion = null);
        pump(80);
        Check(!vm.ShowChats && !wall.IsEffectivelyVisible, "Region removal");
        PacketReplayChecks.Run(shell, main, pump, shot, Check);
        Console.WriteLine($"CartoMini passed {count} checks");
    }

    private static void CheckTraffic(Action<bool, string> check)
    {
        check(CartoSurface.PacketAge(-1) == L.T("Waiting") && CartoSurface.PacketAge(0) == L.T("Now") &&
            CartoSurface.PacketAge(12_300) == L.F("{0}s ago", 10) && CartoSurface.PacketAge(125_000) == L.F("{0}m ago", 2) &&
            CartoSurface.PacketAge(3_600_000) == L.F("{0}h ago", 1), "Live map age uses coarser steps as the feed gets quiet");
        var colours = new[] { "Text", "Advert", "ACK", "Trace", "Other" }
            .Select(k => ((Avalonia.Media.ISolidColorBrush)CartoSurface.PacketColour(k)).Color);
        check(colours.Distinct().Count() == 5 && CartoSurface.PacketColour("unknown") == CartoSurface.PacketColour("Other"),
            "Distinct reusable packet colours, including the fallback");

        var queue = new CartoTrailQueue();
        var active = queue.Active;
        void Route(string path, long time, string kind = "Text", bool local = false, string? hash = null)
        {
            CartoTrailQueue.Trail? previous = null;
            for (int i = 1; i < path.Length; ++i)
            {
                var link = new CartoFeed.Link(path[i-1].ToString(), path[i].ToString(), time,
                    kind, PacketHash: hash, Step: i - 1);
                queue.Append(new(default, default, link), time, local, ref previous);
            }
        }

        Route("ABCD", 100);
        check(queue.FrameDelay(100, false, false, false) is >= 100 and <= 120 &&
              queue.FrameDelay(100, false, true, false) == 40 &&
              queue.FrameDelay(100, false, false, true) == 70 &&
              queue.FrameDelay(100, false, true, true) == 40,
            "Phone and desktop cards use fewer paints than the full map");
        Route("ABCE", 170);
        Route("ABCE", 210);
        check(active.Count == 4 && active[2].Parent == active[1].Ticket && active[3].Parent == active[1].Ticket &&
              active[2].Start == active[3].Start && active[2].Start == 100 + 2 * CartoTrailQueue.FlightMs,
            "Shared prefix travels once and both branches leave the repeater on arrival");
        Route("ABCD", 250, "ACK");
        Route("XBCD", 280);
        Route("ABCD", 1200);
        check(active.Count == 13, "Separate types, suffix-only matches and later bursts stay separate");

        active.Clear();
        Route("ABC", 25, local: true, hash: "1");
        Route("ABD", 40, local: true, hash: "1");
        Route("ABE", 50, local: true, hash: "2");
        Route("ABC", 55, local: true);
        Route("ABC", 75, local: true);
        check(active.Count == 9, "Private fan-out requires the same local packet hash");
        CartoTrailQueue.Trail? gap = active[0];
        queue.Append(new(default, default, new("B", "C", 25, PacketHash: "1", Step: 3)), 80, true, ref gap);
        check(active.Count == 10 && active[^1].Start == 80, "Missing hops break a trail even at a matching station");
        queue.Trim(3);
        check(active.Count == 3, "Bound concurrent trails");
        queue.Expire(5000, 1000);
        check(active.Count == 0, "Idle trail queue empties");
        Route("ABCD", 5000);
        for (int i = 0; i < 28; i++) Route("AB", 5000, local: true);
        check(queue.FrameDelay(5100, false, false, false) == CartoTrailQueue.FlightMs / 5 &&
              queue.FrameDelay(5100, false, true, false) == 40 &&
              queue.FrameDelay(5100, true, false, false) == 84 &&
              queue.FrameDelay(5100, false, false, true) == CartoTrailQueue.FlightMs / 7 &&
              queue.FrameDelay(5100, true, false, true) == 84,
            "Crowded minis share paints without slowing the full map or wallpaper");
        queue.TrimMini(5800);
        check(active.Count == 28 && active[0].Start == 5700 && active[1].Start == 6400,
            "A crowded mini preserves moving and scheduled branches before fading tails");
        active.Clear();
        Route("AB", 6000);
        check(queue.FrameDelay(6800, false, false, false) > queue.FrameDelay(6000, false, false, false) &&
              queue.FrameDelay(6800, false, false, true) > queue.FrameDelay(6000, false, false, true),
            "A visible trail wakes a sleeping mini and slows down for the tail");
    }

    private static void CheckHistoryLifetime(Action<bool, string> check)
    {
        var history = new CartoFeed.HistoryDemand();
        var net = new CartoFeed.Network { Ready = true, Connected = true };
        net.Nodes["a"] = new(42, -80, true);
        for (int i = 0; i < 20_000; i++) net.Record(i.ToString(), new("a", "b", i));
        static void Card(CartoFeed.Hop[] _, string? __, CartoFeed.Station? ___) { }
        static void Full(CartoFeed.Hop[] _, string? __, CartoFeed.Station? ___) { }
        history.Set(Card, true);
        history.Set(Card, true);
        history.Set(Full, true);
        history.Set(Card, false);
        check(history.Required && net.Links.Count == 20_000, "A second map can still use history");
        history.Set(Full, false);
        check(!history.Required, "Closing the last history consumer releases its request");
        net.ForgetRoutes();
        check(net.Links.Count == 0 && net.Links.EnsureCapacity(0) == 0 &&
              net.Ready && net.Connected && net.Nodes.ContainsKey("a"),
            "Releasing history frees the route table and leaves the live station map intact");
        history.Set(Card, true);
        check(history.Required, "A card can request a fresh route snapshot after releasing history");
    }

    private static async Task CheckEventStreamAsync()
    {
        static MemoryStream Input(string value) => new(System.Text.Encoding.UTF8.GetBytes(value));
        const string hello = "event: hello\ndata: {\"seq\":9}\n\n";
        const string status = "event: status\ndata: {\"seq\":12}\n\n";
        var large = new string('x', 20_000);
        using var feed = Input(hello + "event: other\ndata: ignored\n\n" +
            "event: node\r\ndata: {\"seq\":10,\r\ndata: \"name\":\"Érable 🗺\"}\r\n\r\n" +
            "event: packet\ndata: {\"seq\":11,\"name\":\"" + large + "\"}\n\n" + status);
        var seen = new List<(string, int, string?)>();
        await CartoFeed.ReadEventsAsync(feed, (type, value) =>
            seen.Add((type, value.GetProperty("seq").GetInt32(),
                value.TryGetProperty("name", out var name) ? name.GetString() : null)), default).ConfigureAwait(false);
        if (!seen.SequenceEqual([("hello", 9, null), ("node", 10, "Érable 🗺"),
            ("packet", 11, large), ("status", 12, null)]))
            throw new InvalidOperationException("Lost event data between frames");

        foreach (var invalid in new[] { "data: {} garbage\n\n", "data:\n\n" })
        {
            using var broken = Input("event: packet\n" + invalid);
            try
            {
                await CartoFeed.ReadEventsAsync(broken, (_, _) => { }, default).ConfigureAwait(false);
                throw new InvalidOperationException("Malformed packet accepted");
            }
            catch (System.Text.Json.JsonException) { }
        }

        using var reset = Input("event: reset\ndata: full\n\n" + status);
        try
        {
            await CartoFeed.ReadEventsAsync(reset, (_, _) => { }, default).ConfigureAwait(false);
            throw new InvalidOperationException("Reset did not request another snapshot");
        }
        catch (InvalidDataException) { }

        using var reconnect = Input(hello + status);
        using var stop = new CancellationTokenSource();
        int count = 0;
        try
        {
            await CartoFeed.ReadEventsAsync(reconnect, (type, _) =>
            {
                if (type != "hello" || ++count != 1) throw new InvalidOperationException("Stale event after disconnect");
                stop.Cancel();
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        if (count != 1) throw new InvalidOperationException("Missing hello after reconnect");
    }

    private static async Task CheckSnapshotAsync()
    {
        const string data = """
            {"schemaVersion":2,"bootId":"boot","seq":9,"serverTime":90000000,"status":{"feed":"connected"},
             "nodes":[{"id":"a","lat":43,"lng":-80,"role":"repeater"},{"id":"b","lat":45,"lng":-79,"observer":true},
                      {"id":"skip","lat":93,"lng":-79}],
             "routes":[{"id":"r1","fromId":"a","toId":"b","lastHeard":90000000,"lastKind":"Text"},
                       {"id":"r2","fromId":"b","toId":"a","lastHeard":89999000},
                       {"id":"old","fromId":"a","toId":"b","lastHeard":1}]}
            """;
        static MemoryStream Input(string value) => new(System.Text.Encoding.UTF8.GetBytes(value));
        using var miniStream = Input(data);
        var mini = await CartoFeed.ReadStateAsync(miniStream, default, history: false).ConfigureAwait(false);
        if (mini.World.Links.Count != 0 || mini.World.Nodes.Count != 2 || !mini.World.Connected ||
            !mini.World.Nodes["a"].Relay || !mini.World.Nodes["b"].Observer || mini.Boot != "boot" || mini.Cursor != 9)
            throw new InvalidOperationException("Live-only mini must load stations and cursor without route history");
        using var stream = Input(data);
        var (world, boot, cursor) = await CartoFeed.ReadStateAsync(stream, default).ConfigureAwait(false);
        if (!world.Connected || boot != "boot" || cursor != 9 || world.Nodes.Count != 2 ||
            !world.Nodes["a"].Relay || !world.Nodes["b"].Observer || world.Links.Count != 2 ||
            world.Links["r1"].Kind != "Text" || world.Links["r2"].Kind != "Other" ||
            !ReferenceEquals(world.Links["r1"].From, world.Links["r2"].To))
            throw new InvalidOperationException("Snapshot must preserve station roles, event cursor and recent routes");
        var original = world.Links["r1"];
        world.Record("r1", new(new string('a', 1), new string('b', 1), original.Heard + 1, "ACK", Step: 3));
        world.Record("r1", original);
        var updated = world.Links["r1"];
        if (!ReferenceEquals(updated.From, original.From) || !ReferenceEquals(updated.To, original.To)
            || updated.Step != 3 || updated.Kind != "ACK" || updated.Heard != original.Heard + 1)
            throw new InvalidOperationException("Live updates must keep shared endpoints and the newest route details");
        using var malformed = Input(data.Replace("schemaVersion", "missing"));
        try
        {
            await CartoFeed.ReadStateAsync(malformed, default).ConfigureAwait(false);
            throw new InvalidOperationException("Missing schema accepted");
        }
        catch (InvalidDataException) { }
    }

    private static void CheckSignalAndCache(Action<bool, string> check)
    {
        LocalRelay Relay(string key) => new(key.PadRight(64, '0'), key, 43.47, -80.5, ContactType.Repeater, null);
        var radio = new CartoRadio([Relay("01"), Relay("02"), Relay("0311"), Relay("0322")]);
        var rx = new RxLogRecord { PathLength = 3, PathNodes = [1, 3, 2], PayloadType = 5, ChannelName = "#ykf" };
        var isolated = radio.Add(rx, true);
        check(isolated.Length == 2 && isolated.All(h => h.From == h.To), "Never join across ambiguous radio hops");
        check(radio.Add(rx, true).Length == 0, "Live log overlap cannot duplicate a saved reception");
        var link = radio.Add(new RxLogRecord { PathLength = 2, PathNodes = [1, 2], PayloadType = 5, ChannelName = "#ykf" }, true).Single();
        check(link.Link.Kind == "Text" && link.Link.Channel == "#ykf" && link.From != link.To, "Typed channel link");
        foreach (var route in Enum.GetValues<RouteType>())
        {
            var local = new CartoRadio([Relay("01"), Relay("02")]);
            var input = new RxLogRecord
            {
                RouteType = (int)route, PathLength = 2, PathNodes = [1, 2],
                ChannelName = "#ykf", PacketHash = "1234567812345678", RawPayload = [42], DecodedText = "test"
            };
            var copy = CartoRadio.RouteOnly(input);
            int expected = route.IsFlood() ? 1 : 0;
            check(copy.Route == route && copy.PacketHash == input.PacketHash && copy.RawPayload.Length == 0 && copy.DecodedText == null &&
                local.Add(copy, true).Length == expected && local.Count == 1 && local.Channels.Contains("#ykf"),
                $"Live {route} preserves the count but only draws traversed hops");
            var history = new CartoRadio([Relay("01"), Relay("02")]);
            history.Add(input, false);
            check(history.World.Links.Count == expected, $"Replay {route} draws only traversed hops");
        }
        check(radio.Add(new RxLogRecord { PathLength = 258, PathNodes = [1, 2] }, true).Length == 0,
            "An invalid path length cannot wrap into a mapped route");
        var snapshot = Enumerable.Range(0, 48000).Select(i =>
            new CartoFeed.Link(i % 2 == 0 ? "a" : "b", "x", 48000 - i, "Text", "#ykf")).ToArray();
        var matches = CartoSurface.InWindow(snapshot, ["a"], 101, 301, "a", "Text", "#YKF", CancellationToken.None);
        check(matches.Length == 100 && matches[0].Heard == 102 && matches[^1].Heard == 300 &&
            CartoSurface.After(matches, 104) == 2 && CartoSurface.After(matches, 300) == matches.Length,
            "Dense playback filters by viewport, time, type, repeater and channel, then seeks inclusive");
        var sun = CartoSurface.Sun(new DateTimeOffset(2026, 6, 21, 12, 0, 0, TimeSpan.Zero));
        check(sun.Declination > .39 && Math.Abs(sun.Noon) < 2, "June solar position");
        var tone = FieldChime.Tone(5);
        check(FieldChime.Pitch(-15) < FieldChime.Pitch(10) && tone.AsSpan(0, 4).SequenceEqual("RIFF"u8),
            "SNR maps to a rising PCM field tone");
        using var temp = new Scratch();
        string PathFor(int z, int x, int y) => Path.Combine(temp.Root, $"{z}-{x}-{y}.pbf");
        var store = new OfflineAreaStore(temp.Root, PathFor);
        File.WriteAllBytes(PathFor(0, 0, 0), [1, 3, 5]);
        var area = store.Save("Map fixture", "Dark", new GeoBounds(43.5, 43.4, -80.6, -80.5), 2, 1);
        check(area.Tiles == 1 && area.Total == 2 && area == store.List().Single(), "Package reports partial cache coverage");
        File.Delete(PathFor(0, 0, 0));
        store.Restore(area);
        check(File.ReadAllBytes(PathFor(0, 0, 0)).SequenceEqual(new byte[] { 1, 3, 5 }), "Offline restore after clearing cache");
        store.Remove(area);
        check(store.List().Count == 0 && File.Exists(PathFor(0, 0, 0)), "Removing an area preserves shared tiles");
    }

    private sealed class Scratch : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("carto-map-").FullName;
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
