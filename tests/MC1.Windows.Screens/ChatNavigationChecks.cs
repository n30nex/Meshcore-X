using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class ChatNavigationChecks
{
    public static void Paint(MainWindow window)
    {
        // Include layout, queued scroll placement and rendering, with no fixed delays.
        for (int pass = 0; pass < 3; pass++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump)
    {
        // First layout can outlast the harness startup interval on a busy runner.
        // Wait for the idle callback, without including it in the navigation timings.
        Paint(window);
        for (int i = 0; i < 30 && main.ChatsPage == null; i++) pump(50);
        var prepared = window.GetVisualDescendants().OfType<ChatsView>().SingleOrDefault();
        if (main.CurrentPage != main.Home || main.Chats.Active != null || prepared is not { IsEffectivelyVisible: false } ||
            prepared.GetVisualDescendants().OfType<ConversationView>().Any())
            throw new InvalidOperationException("Home should prepare only the hidden chat list");
        Console.WriteLine("PASS Idle Home prepares the chat list without opening a conversation");
        ChatTabChecks.Run(window, main);

        // Populate two long public channels with alternating senders and wrapped text.
        var now = DateTimeOffset.UtcNow.AddMinutes(-10);
        foreach (int slot in new[] { 0, 2 })
        {
            for (int i = 0; i < 240; i++)
            {
                var stamp = (uint)now.AddSeconds(i).ToUnixTimeSeconds();
                AppHost.Core.Db.SaveMessage(new() { RadioId = "demo", ChannelIndex = slot,
                    Id = $"bench{slot}-{i}", SenderName = i % 2 == 0 ? "Cedar Hill" : "Pine Ridge",
                    Text = i % 4 == 0 ? "How is the signal from the trailhead? Checking in from the bridge on the other side of the park." : $"Signal check {i}",
                    Timestamp = stamp, SortDate = stamp * 1000L, CreatedAt = stamp * 1000L, IsRead = i != 239 });
            }
        }
        main.Chats.Reload();
        T Named<T>(string name) where T : Control => window.GetVisualDescendants()
            .OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException(name);
            Console.WriteLine($"PASS {name}");
        }
        bool InView(string id)
        {
            var view = Named<ScrollViewer>("Scroller");
            return Named<ItemsControl>("MessageList").GetRealizedContainers().Any(row =>
                row.DataContext is MessageItemViewModel item && item.Id == id &&
                row.TranslatePoint(default, view) is { } p && p.Y < view.Viewport.Height && p.Y + row.Bounds.Height > 0);
        }
        int maxRows = 0;
        void Select(int slot) => main.Chats.Selected = main.Chats.Conversations.First(c => c.Key == $"ch:{slot}");
        double Measure(string description, Action action, int slot)
        {
            var timer = Stopwatch.StartNew();
            action();
            var handler = timer.Elapsed.TotalMilliseconds;
            // Include layout and a rendered frame containing this channel's visible message.
            // Do not report the navigation callback time as a completed render.
            double firstBubble;
            do
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (timer.Elapsed > TimeSpan.FromSeconds(10))
                    throw new InvalidOperationException("Timed out painting the selected chat");
            } while (main.Chats.Active?.Key != $"ch:{slot}" || !InView($"bench{slot}-239"));
            using (var rendered = window.GetLastRenderedFrame() ?? throw new InvalidOperationException("No rendered chat frame"))
                firstBubble = timer.Elapsed.TotalMilliseconds;
            Paint(window);
            timer.Stop();
            var view = Named<ScrollViewer>("Scroller");
            var list = Named<ItemsControl>("MessageList");
            var last = list.ContainerFromIndex(list.ItemCount - 1);
            var bottom = last?.TranslatePoint(new Point(0, last.Bounds.Height), view)?.Y;
            var count = list.GetRealizedContainers().Count();
            maxRows = Math.Max(maxRows, count);
            Console.WriteLine($"{description} {timer.Elapsed.TotalMilliseconds:F1} ms (handler {handler:F1} ms, visible frame {firstBubble:F1} ms), rows {count}/{list.ItemCount}, end {bottom:F1}/{view.Viewport.Height:F1}");
            if (main.Chats.Active?.Key != $"ch:{slot}" || list.ItemCount != 200 || !InView($"bench{slot}-239") ||
                bottom is null || bottom > view.Viewport.Height + 2 || bottom < view.Viewport.Height - 32)
                throw new InvalidOperationException("Expected the latest message at the bottom of the selected channel");
            return timer.Elapsed.TotalMilliseconds;
        }

        Select(0);
        Paint(window);
        Check(AppHost.Core.Db.GetMessage("bench0-239")?.IsRead == false,
            "Preparing Public while hidden leaves zero-badge message flags unchanged");
        Measure("First Chats", () => main.Navigate(Page.Chats), 0);
        Check(AppHost.Core.Db.GetMessage("bench0-239") is { IsRead: true, MentionSeen: true } &&
            AppHost.Core.Db.GetMessage("bench2-239")?.IsRead == false,
            "Displaying Public repairs its stale read flags without reading #ykf");
        var initial = Named<ScrollViewer>("Scroller");
        bool reused = true;
        var switches = new List<double>();
        var returns = new List<double>();
        // A full benchmark exercises each direction 30 times. Keep smoke runs short.
        int passes = Environment.GetEnvironmentVariable("XCAN_CHAT_BENCHMARK") == "1" ? 60 : 4;
        for (int i = 0; i < passes; i++)
        {
            var slot = i % 2 == 0 ? 2 : 0;
            var rows = Named<ItemsControl>("MessageList").GetRealizedContainers().OfType<Border>().ToArray();
            var previous = rows.Select(b => b.Child!).ToArray();
            // Recycling the same objects after tearing down the entire tail is still a regression.
            var attached = rows.ToHashSet();
            void Detached(object? sender, EventArgs _) { if (sender is Border row) attached.Remove(row); }
            foreach (var row in rows) row.DetachedFromVisualTree += Detached;
            try { switches.Add(Measure("Switch channel", () => Select(slot), slot)); }
            finally { foreach (var row in rows) row.DetachedFromVisualTree -= Detached; }
            var switched = Named<ItemsControl>("MessageList");
            if (!switched.GetRealizedContainers().OfType<Border>().Any(attached.Contains))
                throw new InvalidOperationException("Switching equal-length channels detached every tail row");
            CheckRowIndices(switched, main);
            if (previous.Any(b => b.DataContext is MessageItemViewModel item && item.Conversation != main.Chats.Active))
                throw new InvalidOperationException("A recycled message template retained the previous channel");
            if (switched.GetRealizedContainers().OfType<Border>().Any(b => b.Child?.DataContext != b.DataContext))
                throw new InvalidOperationException("A message template is bound to the wrong row");
            main.Navigate(Page.Home);
            Paint(window);
            returns.Add(Measure("Return to Chats", () => main.Navigate(Page.Chats), slot));
            reused &= initial == Named<ScrollViewer>("Scroller");
        }
        Console.WriteLine("PASS Equal-length channel switches keep tail rows attached and correctly indexed");
        static double Median(List<double> values)
        {
            values.Sort();
            return (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2;
        }
        if (passes > 4)
        {
            foreach (var slot in new[] { 0, 2 })
            {
                var times = switches.Where((_, i) => (i % 2 == 0 ? 2 : 0) == slot).ToList();
                var median = Median(times);
                Console.WriteLine($"Channel {slot}, {times.Count} switches, median {median:F1} ms, P95 {times[(int)Math.Ceiling(times.Count * .95) - 1]:F1} ms");
            }
        }
        Console.WriteLine($"Median switch {Median(switches):F1} ms, median return {Median(returns):F1} ms");
        SummaryChecks.Run(window, Check);
        SummaryChecks.Chat(window, Check);
        var formatted = main.Chats.Active!.Messages.Count(m => m.HasParsedBody);
        Check(formatted is > 0 and < 60, $"Opening a 200-message channel formatted {formatted} rows");
        Check(!Named<ItemsControl>("MessageList").GetVisualDescendants().OfType<Button>()
            .Any(b => b.Classes.Contains("reception")),
            "Rows without any RX data do not instantiate reception buttons");
        Check(reused && maxRows is > 0 and < 40, "Navigation reuses one viewport and bounds the number of realized rows");
        // Exercise actual context requests without invoking any message command.
        foreach (var slot in new[] { 0, 2 })
        {
            var target = main.Chats.Active!.Messages.Single(m => m.Id == $"bench{slot}-239");
            var row = Named<ItemsControl>("MessageList").GetVisualDescendants().OfType<Grid>()
                .Single(g => g.Name == "Row" && g.DataContext == target);
            Check(row.ContextMenu is null, $"Channel {slot} defers its message menu until requested");
            Check(row.GetVisualDescendants().OfType<ContentControl>().Any(c =>
                    c.Classes.Contains("hoverActions") && !c.IsVisible && !c.GetVisualDescendants().OfType<Button>().Any()),
                $"Channel {slot} leaves actions unbuilt until hover");
            var bubble = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("bubble"));
            var point = bubble.TranslatePoint(new Point(4, bubble.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            Paint(window);
            var react = row.GetVisualDescendants().OfType<Button>().Single(b => b.Flyout is Flyout);
            var flyout = (Flyout)react.Flyout!;
            var picker = (ContentControl)flyout.Content!;
            Check(!picker.GetVisualDescendants().OfType<Expander>().Any(), "The emoji picker waits for a reaction request");
            flyout.ShowAt(react);
            Paint(window);
            Check(picker.Content == target && picker.GetVisualDescendants().OfType<Expander>().Any(),
                $"Channel {slot} opens the emoji picker for the right message");
            flyout.Hide();
            Paint(window);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Paint(window);
            var menu = row.ContextMenu ?? throw new InvalidOperationException("Right-click did not open a message menu");
            var items = menu.Items.OfType<MenuItem>().ToArray();
            var reaction = items.Single(i => i.Tag is "react").Items.OfType<MenuItem>().First();
            Check(menu.IsOpen && menu.DataContext == target && reaction.Command == target.ReactCommand &&
                items.Any(i => i.Command == target.Conversation.ReplyCommand && i.CommandParameter == target),
                $"Channel {slot} reply and reactions target the right-clicked message");
            Select(slot == 0 ? 2 : 0);
            Paint(window);
            Check(!menu.IsOpen && row.ContextMenu is null && reaction.Command is null,
                $"Leaving channel {slot} dismisses the menu and releases its message command");
        }
        CheckReplaySwitch(window, main, pump, Check);
        var composer = Named<TextBox>("Composer");
        composer.Text = "Public draft";
        Paint(window);
        for (int i = 0; i < 24; i++) AppHost.Core.Db.IncrementChannelUnread("demo", 2, false);
        Select(2);
        Paint(window);
        Check(main.Chats.Active!.Messages.SingleOrDefault(m => m.ShowNewDivider) is { } divider && InView(divider.Id),
            "The first unread message is visible even when far from the end");
        composer = Named<TextBox>("Composer");
        Check(string.IsNullOrEmpty(composer.Text), "Selecting a different channel opens its own draft");
        composer.Undo();
        Check(string.IsNullOrEmpty(composer.Text), "Undo cannot recover another channel's draft");
        composer.Text = "Regional draft";
        Select(0);
        Paint(window);
        Check(Named<TextBox>("Composer").Text == "Public draft", "Switching channels preserves separate drafts");
        main.Chats.OpenSearchResult("ch:0", "bench0-5");
        Paint(window);
        Check(InView("bench0-5"), "History search brings an older page into view");
        Select(2);
        Paint(window);
        var current = main.Chats.Active!;
        var list = Named<ItemsControl>("MessageList");
        var viewer = Named<ScrollViewer>("Scroller");
        var scrollPoint = viewer.TranslatePoint(new Point(140, viewer.Viewport.Height / 2), window)!.Value;
        window.MouseMove(scrollPoint);
        for (int i = 0; i < 4 && viewer.Offset.Y > 1; i++)
        {
            window.MouseWheel(scrollPoint, new Vector(0, 500));
            Paint(window);
        }
        var first = current.Messages[0];
        var before = list.ContainerFromIndex(0)?.TranslatePoint(default, viewer)?.Y ??
            throw new InvalidOperationException($"Expected first row after scrolling to the top, offset {viewer.Offset.Y}");
        int changes = 0;
        void Changed(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => changes++;
        current.Messages.CollectionChanged += Changed;
        current.LoadOlderCommand.Execute(null);
        current.Messages.CollectionChanged -= Changed;
        Check(changes == 1, "A history page reaches the virtualizer as a single update");
        Paint(window);
        var previousFirst = current.Messages.IndexOf(first);
        var after = previousFirst > 0 ? list.ContainerFromIndex(previousFirst)?.TranslatePoint(default, viewer)?.Y : null;
        Check(after is { } top && Math.Abs(top - before) <= 2,
            $"Loading an earlier page keeps the previous first message in place (row {previousFirst}, {before} to {after})");
        int Chips() => list.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("footchip"));
        current.AdvancedMode = false;
        Paint(window);
        Check(Chips() == 0, "Compact message rows omit advanced radio controls");
        current.AdvancedMode = true;
        Paint(window);
        Check(Chips() > 0, "Enabling radio details builds signal controls in place");
        current.AdvancedMode = false;
        Paint(window);
        Check(Chips() == 0, "Disabling radio details releases the hidden controls");
        main.Chats.Selected = null;
        Paint(window);
        Check(!window.GetVisualDescendants().OfType<TextBox>().Any(c => c.Name == "Composer" && c.IsEffectivelyVisible),
            "Closing the conversation hides the composer");
        ChatReadingChecks.Run(window, main, Check, minimumRows: 150);
        CheckFollowingLatest(window, main, pump);
        CheckChatMenu(window, prepared);

        // Reattach the desktop shell as on a fresh launch with a saved channel.
        // The demo profile disables auto-connect and uses the sandbox database.
        main.Navigate(Page.Home);
        main.Chats.CloseActive();
        window.DataContext = null;
        Paint(window);
        main.ChatsPage = null;
        main.Chats.ReadingPositions.Clear();
        var core = AppHost.Core;
        core.Db.ClearChannelUnread("demo", 2);
        for (int i = 0; i < 12; i++) core.Db.IncrementChannelUnread("demo", 2, false);
        core.Settings.SetLastConversation("demo|ch:2");
        main.AutoConnectOnLaunch().GetAwaiter().GetResult();
        main.ConnectionOpen = true;
        window.DataContext = main;
        Paint(window);
        pump(250);
        Check(main.ChatsPage == null, "The connection panel keeps startup responsive during chat preparation");
        main.CloseConnection();
        for (int i = 0; i < 30 && main.ChatsPage == null; i++) pump(50);
        Paint(window);
        var restored = window.GetVisualDescendants().OfType<ConversationView>().SingleOrDefault();
        Check(main.CurrentPage == main.Home && main.Chats.Active?.Key == "ch:2" &&
            restored is { IsEffectivelyVisible: false } && restored.DataContext == main.Chats.Active &&
            !core.Messages.IsConversationOpen("ch:2") && core.Messages.UnreadCount("ch:2") == 12,
            "Home prepares the saved #ykf thread without reading its messages");
        pump(100);
        var preparedList = restored!.GetVisualDescendants().OfType<ItemsControl>().Single(v => v.Name == "MessageList");
        var readyRows = preparedList.GetRealizedContainers().Select(preparedList.IndexFromContainer).ToArray();
        Check(readyRows.Length is > 1 and < 30 && !restored!.IsEffectivelyVisible && core.Messages.UnreadCount("ch:2") == 12,
            $"Home prepares one viewport and leaves #ykf unread (rows {string.Join(",", readyRows)}, divider {main.Chats.Active!.Messages.ToList().FindIndex(m => m.ShowNewDivider)})");
        var warmed = restored!.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "Scroller");
        var tab = Named<ListBox>("TabBar").GetVisualDescendants().OfType<ListBoxItem>()
            .Single(i => i.DataContext is NavItem { Page: Page.Chats });
        var center = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window)!.Value;
        window.MouseMove(center);
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Paint(window);
        Check(main.CurrentPage == main.Chats && main.Chats.Active is { Key: "ch:2" } opened &&
            core.Messages.IsConversationOpen("ch:2") && core.Messages.UnreadCount("ch:2") == 0 &&
            opened.Messages.SingleOrDefault(m => m.ShowNewDivider) is { } boundary && InView(boundary.Id) &&
            Named<ScrollViewer>("Scroller") == warmed,
            "The first Chats click reuses the saved #ykf viewport and shows the unread divider");
        Check(core.Messages.IsSeenOnArrival("ch:2") == (warmed.Extent.Height - warmed.Offset.Y - warmed.Viewport.Height <= 1),
            "New packets follow the visible viewport after the hidden chat is shown");

        main.Navigate(Page.Home);
        main.Chats.CloseActive();
        window.DataContext = null;
        Paint(window);
        main.ChatsPage = null;
        main.Chats.ReadingPositions.Clear();
        core.Db.ClearChannelUnread("demo", 0);
        core.Settings.SetLastConversation("demo|ch:0");
        window.DataContext = main;
        Paint(window);
        for (int i = 0; i < 30 && main.ChatsPage == null; i++) pump(50);
        // A connection can restore a conversation after the idle list pass.
        main.AutoConnectOnLaunch().GetAwaiter().GetResult();
        Paint(window);
        var restoredList = window.GetVisualDescendants().OfType<ItemsControl>().Single(i => i.Name == "MessageList");
        Check(main.CurrentPage == main.Home && !restoredList.IsEffectivelyVisible &&
              !core.Messages.IsConversationOpen("ch:0") && restoredList.GetRealizedContainers().Count() is > 1 and < 30,
            "A late Public selection warms one viewport without opening the channel");
        var preparedRows = new List<int>();
        restoredList.ContainerPrepared += (_, e) => preparedRows.Add(e.Index);
        main.Navigate(Page.Chats);
        Dispatcher.UIThread.RunJobs(DispatcherPriority.Send);
        Paint(window);
        Check(main.Chats.Active?.Key == "ch:0" && restoredList.ItemCount >= 100 &&
              restoredList.ContainerFromIndex(restoredList.ItemCount - 1) != null &&
              preparedRows.All(i => i >= restoredList.ItemCount - 30),
            $"Restoring a caught-up Public thread skips intermediate rows ({string.Join(",", preparedRows)})");
    }

    private static void CheckChatMenu(MainWindow win, ChatsView prepared)
    {
        var item = prepared.GetVisualDescendants().OfType<ListBoxItem>()
            .First(i => i.IsEffectivelyVisible && i.DataContext is ConversationListItem);
        if (item.ContextMenu != null) throw new InvalidOperationException("Chat menu created before a request");
        var center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), win)!.Value;
        win.MouseMove(center);
        win.MouseDown(center, MouseButton.Right);
        win.MouseUp(center, MouseButton.Right);
        Paint(win);
        var menu = item.ContextMenu ?? throw new InvalidOperationException("Missing chat menu");
        var actions = menu.Items.OfType<MenuItem>().ToArray();
        if (!menu.IsOpen || actions.Length != 5 || actions.Any(a => a.Command == null || a.CommandParameter != item.DataContext))
            throw new InvalidOperationException("Chat menu did not target the requested row");
        menu.Close();
        Paint(win);
        if (item.ContextMenu != null) throw new InvalidOperationException("Chat menu retained after closing");
        Console.WriteLine("PASS On-demand chat menu targets the requested row and releases it on close");
    }

    public static void CheckComposerSend(MainWindow window, MainWindowViewModel main, Action<bool, string> check)
    {
        var core = AppHost.Core;
        var radio = core.RadioId!;
        var now = DateTimeOffset.UtcNow;
        // An incoming packet with a slightly fast clock will still sort after
        // our pending reply. The final row cannot tell us who pressed Send.
        for (int i = 0; i < 48; i++)
        {
            var time = now.AddSeconds(i == 47 ? 60 : i - 48);
            core.Db.SaveMessage(new() { RadioId = radio, ChannelIndex = 0, Id = $"composer-{i}",
                SenderName = "Lake Station", Text = $"Trail report {i}", Timestamp = (uint)time.ToUnixTimeSeconds(),
                SortDate = time.ToUnixTimeMilliseconds(), IsRead = true });
        }
        main.Chats.OpenByKeyForce("ch:0");
        Paint(window);
        var chat = main.Chats.Active!;
        T Named<T>(string name) where T : Control => window.GetVisualDescendants()
            .OfType<T>().Single(c => c.Name == name && c.IsEffectivelyVisible);
        var viewer = Named<ScrollViewer>("Scroller");
        var point = viewer.TranslatePoint(new Point(100, viewer.Viewport.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseWheel(point, new Vector(0, 10));
        Paint(window);
        chat.ReplyCommand.Execute(chat.Messages.Single(m => m.Id == "composer-40"));
        var composer = Named<TextBox>("Composer");
        composer.Focus();
        composer.Text = "On our way";
        Paint(window);
        double Remaining() => viewer.Extent.Height - viewer.Viewport.Height - viewer.Offset.Y;
        check(Remaining() > 120 && chat.ReplyingTo != null, "Reply starts while reading earlier messages");
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
        Paint(window);

        var sent = chat.Messages.Single(m => m.IsOutgoing && m.Text == "@[Lake Station] On our way");
        check(chat.ReplyingTo == null && string.IsNullOrEmpty(composer.Text) && chat.Messages[^1].Id == "composer-47",
            "Enter sends only the mention and reply with a later incoming row");
        var row = Named<ItemsControl>("MessageList").ContainerFromIndex(chat.Messages.IndexOf(sent));
        check(Remaining() <= 1 && row?.TranslatePoint(default, viewer) is { } top &&
              top.Y >= -1 && top.Y + row.Bounds.Height <= viewer.Viewport.Height + 1 &&
              !window.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "JumpButton" && b.IsEffectivelyVisible),
            "Sending from history follows the latest row and keeps the reply visible after the composer shrinks");
        main.Navigate(Page.Home);
        main.Chats.CloseActive();
    }

    private static void CheckReceptionRelays(Action<bool, string> check)
    {
        // Use an independent fixture to avoid changing the chat or its map while timing it.
        var db = new MC1.Core.Data.AppDatabase(AppHost.Core.Db.Path + ".relay-test");
        var radio = Guid.NewGuid().ToString("N");
        static byte[] Key(byte prefix, byte suffix) => [prefix, suffix, .. new byte[30]];
        const int repeater = (int)MeshCore.ContactType.Repeater;
        void Discovered(byte first, byte second) => db.UpsertDiscoveredNode(radio,
            new MC1.Core.Models.DiscoveredNodeRecord { Type = repeater, PublicKey = Key(first, second),
                Name = "Discovered" }.ToMeshContact());
        Discovered(0xAB, 1);
        Discovered(0xAB, 2);
        Discovered(0xCD, 3);
        db.UpsertContact(new() { RadioId = radio, PublicKey = Key(0xAB, 1), Type = repeater,
            Name = "Known", Nickname = "Alias", DraftText = "not needed" });
        // A contact of a different type must still hide a blocked discovered repeater.
        db.UpsertContact(new() { RadioId = radio, PublicKey = Key(0xCD, 3), IsBlocked = true });
        db.UpsertContact(new() { RadioId = radio, PublicKey = Key(0xEF, 4), Type = repeater });
        db.UpsertContact(new() { RadioId = "other", PublicKey = Key(0xAB, 5), Type = repeater });
        var relays = db.GetReceptionRelays(radio, ["ab", "AB01", "CD"]);
        check(relays.Length == 3 && relays.All(r => r.Contact?.DraftText == null) &&
            MessageReceptionViewModel.ResolveLocal("AB", [], relays).Confidence == "ambiguous" &&
            MessageReceptionViewModel.ResolveLocal("AB01", [], relays).Label.Contains("Alias") &&
            MessageReceptionViewModel.ResolveLocal("CD", [], relays).Confidence == "none",
            "Reception lookup merges matching aliases, respects blocks, collisions and radio boundaries");
    }

    private static void CheckReplaySwitch(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        CheckReceptionRelays(check);
        void Select(int slot) => main.Chats.Selected = main.Chats.Conversations.Single(c => c.Key == $"ch:{slot}");
        void WaitForPacket()
        {
            for (var i = 0; i < 80 && main.Chats.Active?.Reception is not { Busy: false, Timeline.Count: 2 }; i++) pump(25);
            check(main.Chats.Active is { InspectedMessage.Id: "m3", Reception: { Busy: false, Timeline.Count: 2 } },
                "The #ykf panel shows its own two local arrivals");
        }

        Select(2);
        Paint(window);
        var chat = main.Chats.Active!;
        var viewer = window.GetVisualDescendants().OfType<ScrollViewer>().Single(c => c.Name == "Scroller" && c.IsEffectivelyVisible);
        var list = viewer.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
        chat.OpenReceptionCommand.Execute(chat.Messages.Single(m => m.Id == "m3"));
        WaitForPacket();
        Paint(window);
        viewer.ScrollToEnd();
        Paint(window);
        var packet = chat.Reception!;
        var firstCard = window.GetVisualDescendants().OfType<Button>()
            .First(b => ReferenceEquals(b.DataContext, packet.RouteChoices[0]) && b.Classes.Contains("path"));
        var restores = 0;
        chat.ReadingRestored += () => restores++;
        ShellView.ShowReplayAsync(viewer, packet.CreateReplay()).GetAwaiter().GetResult();
        Paint(window);
        check(chat.ReadingPosition is { Id: null, SelectedId: "m3" }, "Replay remembers the selected packet at the live end");
        window.GetVisualDescendants().OfType<PropagationView>().Single().FindControl<Button>("Return")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Paint(window);
        check(restores == 0 && chat.Reception == packet && viewer.Extent.Height - viewer.Offset.Y - viewer.Viewport.Height <= 1,
            "Returning from replay keeps the mounted tail without repeating virtual list placement");

        var timer = Stopwatch.StartNew();
        Select(0);
        Paint(window);
        Console.WriteLine($"Public after #ykf replay {timer.Elapsed.TotalMilliseconds:F1} ms");
        CheckRowIndices(list, main);
        var attached = list.GetRealizedContainers().ToHashSet();
        void Detached(object? sender, EventArgs _) { if (sender is Control row) attached.Remove(row); }
        var original = attached.ToArray();
        foreach (var row in original) row.DetachedFromVisualTree += Detached;
        try
        {
            Select(2);
            check(main.Chats.Active?.Reception == null, "Restored packet layout waits for the chat frame");
            Paint(window);
            WaitForPacket();
            Paint(window);
            CheckRowIndices(list, main);
            var restoredPath = main.Chats.Active!.Reception!.RouteChoices[0];
            check(ReferenceEquals(firstCard.DataContext, restoredPath) &&
                !ReferenceEquals(restoredPath, packet.RouteChoices[0]),
                "A restored path card reuses its control with the new packet binding");
            check(firstCard.IsEffectivelyVisible, "The restored path card is visible");
            check(ReferenceEquals(firstCard.CommandParameter, restoredPath) &&
                ReferenceEquals(firstCard.Command, main.Chats.Active.Reception.PickRouteCommand),
                "The restored path command and parameter belong to the new report");
            check(list.GetRealizedContainers().Any(attached.Contains) && list.ContainerFromIndex(list.ItemCount - 1) != null,
                "Restoring a saved packet keeps live tail rows attached and correctly indexed");
        }
        finally { foreach (var row in original) row.DetachedFromVisualTree -= Detached; }
        var report = main.Chats.Active!.Reception!;
        var route = report.RouteChoices[^1];
        report.PickRouteCommand.Execute(route);
        if (report.Selected == null) report.FocusArrivalCommand.Execute(route.Arrivals[^1]);
        var chosen = report.Selected!;
        Paint(window);
        Select(0);
        Paint(window);
        check(main.Chats.Active is { Key: "ch:0", InspectionOpen: false },
            "The #ykf route stays out of Public");
        Select(2);
        Paint(window);
        WaitForPacket();
        Paint(window);
        var reopened = main.Chats.Active!.Reception!;
        check(reopened.TimelineExpanded && reopened.FocusedPath?.Key == route.Key &&
            reopened.Selected is { Highlighted: true } selected && selected.At == chosen.At &&
            selected.ObserverId == chosen.ObserverId && !ReferenceEquals(selected, chosen) &&
            reopened.DisplayRows.Contains(selected),
            "A selected #ykf route and receiver reopen on the new report after switching channels");

        // A second selection before idle prevents the deferred packet from appearing.
        Select(0);
        Select(2);
        var superseded = main.Chats.Active!;
        Select(0);
        Paint(window);
        check(!superseded.InspectionOpen && superseded.Reception == null && main.Chats.Active is { Key: "ch:0", InspectionOpen: false },
            "Rapid switching cannot publish a retired #ykf packet in Public");
        main.Chats.ReadingPositions.Clear();
    }

    private static void CheckRowIndices(ItemsControl list, MainWindowViewModel main)
    {
        var messages = main.Chats.Active!.Messages;
        foreach (var row in list.GetRealizedContainers())
        {
            var index = list.IndexFromContainer(row);
            if (index < 0 || index >= messages.Count || list.ContainerFromIndex(index) != row ||
                row.DataContext != messages[index])
                throw new InvalidOperationException($"Realized row does not match the active message at index {index}");
        }
    }

    private static void CheckFollowingLatest(MainWindow window, MainWindowViewModel main, Action<int> pump)
    {
        // Reuse the sandbox channels after the long-history checks. Different message
        // counts and heights force the virtual panel to revise its extent estimates.
        var db = AppHost.Core.Db;
        var now = DateTimeOffset.UtcNow.AddMinutes(-6);
        foreach (var (slot, count) in new[] { (0, 152), (2, 20) })
        {
            db.ClearChannelMessages("demo", slot);
            db.ClearChannelUnread("demo", slot);
            for (int i = 0; i < count; i++)
            {
                var stamp = (uint)now.AddSeconds(i).ToUnixTimeSeconds();
                db.SaveMessage(new() { RadioId = "demo", ChannelIndex = slot, Id = $"tail{slot}-{i}",
                    SenderName = i % 3 == 0 ? "Blue Heron" : "Lake Station",
                    Text = i % 5 == 0 ? "Checking the signal from the trailhead. Is anyone receiving this near the lake?\nI can hear the repeater clearly."
                        : $"Signal report {i}",
                    Timestamp = stamp, SortDate = stamp * 1000L, CreatedAt = stamp * 1000L, IsRead = slot != 0 || i < count - 2 });
            }
        }
        for (int i = 0; i < 2; i++) db.IncrementChannelUnread("demo", 0, false);
        main.Chats.Reload();
        var width = window.Width;
        foreach (int slot in new[] { 0, 2, 0, 2, 0, 2, 0 })
        {
            int count = slot == 0 ? 152 : 20;
            main.Chats.Selected = main.Chats.Conversations.Single(c => c.Key == $"ch:{slot}");
            var chat = main.Chats.Active!;
            void VerifyEnd(string phase)
            {
                Paint(window);
                var view = window.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(v => v.Name == "Scroller" && v.IsEffectivelyVisible);
                var list = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
                var row = list.ContainerFromIndex(count - 1);
                var top = row?.TranslatePoint(default, view)?.Y;
                var bottom = top + row?.Bounds.Height;
                if (list.ItemCount != count || row?.DataContext is not MessageItemViewModel item ||
                    item.Id != $"tail{slot}-{count - 1}" || top is null || top < -1 || bottom > view.Viewport.Height + 1)
                    throw new InvalidOperationException($"Channel {slot} lost the latest message after {phase} " +
                        $"(row {top:F1}–{bottom:F1}, viewport {view.Viewport.Height:F1})");
            }

            VerifyEnd("selection");
            // Apply the two asynchronous reception updates after the first layout
            // without waiting for any real RX traffic or contacting Beacon.
            foreach (var message in chat.Messages)
                message.ReceptionBadge = new("1 local path", "Local", LocalOnly: true, Count: 1);
            VerifyEnd("local reception");
            foreach (var message in chat.Messages)
                message.ReceptionBadge = new("12 Beacon stations", "Beacon", Matched: true, Count: 12);
            VerifyEnd("Beacon update");
            main.Navigate(Page.Home);
            Paint(window);
            main.Navigate(Page.Chats);
            VerifyEnd("returning from Home");
            window.Width = width - 240;
            VerifyEnd("narrowing the window");
            window.Width = width;
            VerifyEnd("restoring the width");
        }
        // Changing the realized range can change the extent during wheel input too.
        // A reader moving up must not be pulled back to the end by that reflow.
        pump(550);
        var viewer = window.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(v => v.Name == "Scroller" && v.IsEffectivelyVisible);
        var messages = viewer.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
        double Remaining() => viewer.Extent.Height - viewer.Offset.Y - viewer.Viewport.Height;
        (int Index, string Id, double Top) FirstVisible() => messages.GetRealizedContainers()
            .Select(row => (Index: messages.IndexFromContainer(row), Id: ((MessageItemViewModel)row.DataContext!).Id,
                Top: row.TranslatePoint(default, viewer)!.Value.Y, row.Bounds.Height))
            .Where(row => row.Top + row.Height > 0 && row.Top < viewer.Viewport.Height)
            .OrderBy(row => row.Top).Select(row => (row.Index, row.Id, row.Top)).First();
        int first = FirstVisible().Index;
        var bubble = messages.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("bubble") &&
            b.IsEffectivelyVisible && b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), viewer) is { } p &&
            p.Y > 40 && p.Y < viewer.Viewport.Height - 40);
        var point = bubble.TranslatePoint(new Point(bubble.Bounds.Width / 2, bubble.Bounds.Height / 2), window)!.Value;
        int wheels = 0;
        viewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => wheels++, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        window.MouseMove(point);
        for (int i = 0; i < 6; ++i)
        {
            window.MouseWheel(point, new Vector(0, 1));
            Paint(window);
        }
        pump(150);
        var anchor = FirstVisible();
        if (wheels == 0 || Remaining() < 80 || anchor.Index >= first)
            throw new InvalidOperationException($"Scrolling up must leave the end (events {wheels}, rows {first}->{anchor.Index}, " +
                $"offset {viewer.Offset.Y:F1}, remaining {Remaining():F1})");
        Console.WriteLine("PASS A wheel scroll can leave the end of a virtualized channel");
        Console.WriteLine("PASS Public and #ykf keep the newest message fully visible through channel switches, reception updates and resizing");

        // Compare against the original clipped row on every trip. A small error saved
        // as the next anchor can grow into a completely different page of history.
        for (int trip = 1; trip <= 3; trip++)
        {
            main.Chats.Selected = main.Chats.Conversations.Single(c => c.Key == "ch:2");
            Paint(window);
            if (messages.ItemCount != 20 || FirstVisible().Id == anchor.Id)
                throw new InvalidOperationException("Expected the shorter #ykf history between visits to Public");
            CheckRowIndices(messages, main);
            main.Chats.Selected = main.Chats.Conversations.Single(c => c.Key == "ch:0");
            Paint(window);
            CheckRowIndices(messages, main);
            var chat = main.Chats.Active!;
            // Deliver each badge batch on its own layout cycle, after the initial
            // placement callbacks. No network, timer or artificial delay is needed.
            foreach (var badge in new[] { new ReceptionBadge("1 local path", "Local", LocalOnly: true, Count: 1),
                                          new ReceptionBadge("12 Beacon stations", "Beacon", Matched: true, Count: 12) })
            {
                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var message in chat.Messages) message.ReceptionBadge = badge;
                }, DispatcherPriority.Background);
                Paint(window);
                var restored = FirstVisible();
                if (restored.Id != anchor.Id || Math.Abs(restored.Top - anchor.Top) > 2)
                    throw new InvalidOperationException($"Public reading position drifted on trip {trip} after {badge.Label}: " +
                        $"{anchor.Id}@{anchor.Top:F1} -> {restored.Id}@{restored.Top:F1}");
            }
        }
        Console.WriteLine("PASS Public keeps the same reading position through three #ykf trips and late reception updates");

        // Reuse a visible text row for coordinates, then switch back. Hidden maps
        // should not be allocated for the rest of a plain-text conversation.
        var active = main.Chats.Active!;
        int index = anchor.Index + 1;
        var plain = active.Messages[index];
        int Maps() => messages.GetVisualDescendants().OfType<MC1.Windows.Controls.MapControl>().Count();
        if (Maps() != 0) throw new InvalidOperationException("Text rows created map controls");
        active.Messages[index] = MessageItemViewModel.From(new MC1.Core.Models.MessageRecord
        {
            RadioId = "demo", ChannelIndex = 0, Id = "map-test", SenderName = "Trail",
            Text = "Meet at 1.000000, 1.000000", Timestamp = (uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        }, active);
        Paint(window);
        if (Maps() != 1 || !messages.GetVisualDescendants().OfType<MC1.Windows.Controls.MapControl>().Single().IsEffectivelyVisible)
            throw new InvalidOperationException("Expected one visible coordinate preview");
        active.Messages[index] = plain;
        Paint(window);
        if (Maps() != 0) throw new InvalidOperationException("Map retained on a recycled text row");
        Console.WriteLine("PASS Coordinate previews appear on demand and are released for text rows");

        // Reflow after the inspector has already opened, as when a delayed
        // badge or wrapped preview changes the measured height above a packet.
        var selectedRow = messages.GetRealizedContainers()
            .Where(row => row.TranslatePoint(default, viewer) is { } pos &&
                pos.Y > 85 && pos.Y + row.Bounds.Height < viewer.Viewport.Height - 45)
            .OrderBy(row => Math.Abs(row.TranslatePoint(default, viewer)!.Value.Y - viewer.Viewport.Height / 2))
            .First();
        int packetIndex = messages.IndexFromContainer(selectedRow);
        var packet = active.Messages[packetIndex];
        double PacketTop() => messages.ContainerFromIndex(packetIndex)?.TranslatePoint(default, viewer)?.Y ?? -10000;
        double beforeDock = PacketTop();
        active.OpenReceptionCommand.Execute(packet);
        Paint(window);
        if (active.InspectedMessage != packet || Math.Abs(PacketTop() - beforeDock) > 2)
            throw new InvalidOperationException($"Public packet moved on dock: {beforeDock} -> {PacketTop()}");
        var earlier = messages.ContainerFromIndex(packetIndex - 1)!;
        var min = earlier.MinHeight;
        earlier.MinHeight = earlier.Bounds.Height + 90;
        Paint(window);
        if (Math.Abs(PacketTop() - beforeDock) > 2)
            throw new InvalidOperationException($"Public packet jumped after late layout: {beforeDock} -> {PacketTop()}");
        earlier.MinHeight = min;
        Paint(window);
        active.CloseInspectionCommand.Execute(null);
        Paint(window);
        if (Math.Abs(PacketTop() - beforeDock) > 2)
            throw new InvalidOperationException($"Public packet moved on close: {beforeDock} -> {PacketTop()}");
        Console.WriteLine("PASS Public keeps the selected packet in place when earlier rows change height");

        // Reproduce the two live arrival paths in the offline demo database. An
        // inactive window and a closed channel both accumulate real unread counts.
        var service = AppHost.Core.Messages;
        var jump = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "JumpButton");
        void Receive(int slot, int sequence)
        {
            bool read = service.IsSeenOnArrival($"ch:{slot}");
            var stamp = (uint)now.AddSeconds(180 + sequence).ToUnixTimeSeconds();
            db.SaveMessage(new() { RadioId = "demo", ChannelIndex = slot, Id = $"arrival-{sequence}",
                SenderName = "Lake Station", Text = $"New report {sequence}", Timestamp = stamp,
                SortDate = stamp * 1000L, CreatedAt = stamp * 1000L,
                ContainsSelfMention = true, IsRead = read, MentionSeen = read });
            if (!read) db.IncrementChannelUnread("demo", slot, true);
            if (main.Chats.Active!.Key == $"ch:{slot}") main.Chats.Active.LoadMessages();
            Paint(window);
        }
        void Select(int slot)
        {
            main.Chats.Selected = main.Chats.Conversations.Single(c => c.Key == $"ch:{slot}");
            Paint(window);
        }
        void CheckReading((int Index, string Id, double Top) before, string phase, int pending)
        {
            var chat = main.Chats.Active!;
            var channel = db.GetChannel("demo", chat.Channel!.Idx)!;
            var unread = db.GetChannelMessages("demo", channel.Idx, 200).Where(m => !m.IsRead).ToList();
            if (service.IsSeenOnArrival(chat.Key) || channel.UnreadCount != pending ||
                channel.UnreadMentions != pending || unread.Count != pending || unread.Any(m => m.MentionSeen))
                throw new InvalidOperationException($"Stale read state during {phase}: " +
                    $"expected {pending}, badge {channel.UnreadCount}, mentions {channel.UnreadMentions}, unread rows {unread.Count}");
            var after = FirstVisible();
            if (after.Id != before.Id || Math.Abs(after.Top - before.Top) > 2 || !jump.IsEffectivelyVisible)
                throw new InvalidOperationException($"Reading position changed during {phase}: {before} -> {after}");
            var text = jump.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "JumpText").Text;
            if (text?.Split(' ')[0] != pending.ToString())
                throw new InvalidOperationException($"Expected {pending} new messages during {phase}, got {text}");
        }
        void CheckLatest(int sequence)
        {
            Paint(window);
            var chat = main.Chats.Active!;
            if (!service.IsSeenOnArrival(chat.Key) || service.IsUnread(chat.Key) ||
                db.GetChannelMessages("demo", chat.Channel!.Idx, 200).Any(m =>
                    !m.IsRead || (m.ContainsSelfMention && !m.MentionSeen)))
                throw new InvalidOperationException($"Unread flags or badge survived arrival {sequence} at the end");
            var row = messages.ContainerFromIndex(messages.ItemCount - 1);
            if (row?.DataContext is not MessageItemViewModel item || item.Id != $"arrival-{sequence}" ||
                row.TranslatePoint(new Point(0, row.Bounds.Height), viewer) is not { } bottom ||
                bottom.Y > viewer.Viewport.Height + 1 || Remaining() > 1 || jump.IsEffectivelyVisible)
                throw new InvalidOperationException($"Arrival {sequence} should be visible at the end without a stale jump button");
        }

        var reading = FirstVisible();
        Receive(0, 1);
        CheckReading(reading, "a foreground arrival", 1);
        service.AppIsForeground = false;
        Receive(0, 2);
        CheckReading(reading, "a background arrival", 2);
        service.AppIsForeground = true;
        main.Chats.SetVisible(true);
        Paint(window);
        CheckReading(reading, "reactivating Public with unread traffic", 2);
        Select(2);
        if (service.UnreadCount("ch:0") != 2) throw new InvalidOperationException("Leaving Public marked it read");
        Select(0);
        CheckReading(reading, "restoring Public with two unseen mentions", 2);
        Console.WriteLine("PASS Public keeps unread message and mention flags through focus and channel changes");
        var target = jump.TranslatePoint(new Point(jump.Bounds.Width / 2, jump.Bounds.Height / 2), window)!.Value;
        window.MouseMove(target);
        window.MouseDown(target, MouseButton.Left);
        window.MouseUp(target, MouseButton.Left);
        CheckLatest(2);
        Receive(0, 3);
        CheckLatest(3);
        Console.WriteLine("PASS Public holds its position through reactivation and Jump to latest restores following");

        service.SetReadState("ch:0", false);
        main.Chats.Active!.HoldUnread();
        window.MouseMove(point);
        window.MouseWheel(point, new Vector(0, 4));
        Paint(window);
        window.MouseWheel(point, new Vector(0, -120));
        Paint(window);
        if (service.UnreadCount("ch:0") != 1 || main.Chats.Active?.IsMarkedUnread != true)
            throw new InvalidOperationException("Scrolling cleared a manual unread mark");
        main.Chats.ReopenActive("ch:0");
        CheckLatest(3);
        Console.WriteLine("PASS Scrolling preserves a manual unread mark until the chat is reopened");

        Select(2);
        window.MouseMove(point);
        window.MouseWheel(point, new Vector(0, 6));
        Paint(window);
        var regional = FirstVisible();
        if (Remaining() <= 120) throw new InvalidOperationException("Expected older #ykf history");
        Select(0);
        Receive(2, 4);
        Select(2);
        CheckReading(regional, "reopening #ykf with an unread arrival", 1);
        Receive(2, 5);
        CheckReading(regional, "a second #ykf arrival", 2);
        window.MouseWheel(point, new Vector(0, -120));
        CheckLatest(5);
        Receive(2, 6);
        CheckLatest(6);
        Console.WriteLine("PASS Unread #ykf restores older history and wheeling to the bottom clears the jump button");

        int seq = 7;
        foreach (int slot in new[] { 2, 0 })
        {
            Select(slot);
            window.MouseMove(point);
            window.MouseWheel(point, new Vector(0, 1));
            Paint(window);
            var near = FirstVisible();
            if (Remaining() is <= 1 or > 120 || jump.IsEffectivelyVisible)
                throw new InvalidOperationException("A single wheel step should leave the end without showing the generic jump");
            Receive(slot, seq++);
            CheckReading(near, "a message one step from the bottom", 1);
            main.Navigate(Page.Home);
            Paint(window);
            Receive(slot, seq++);
            main.Navigate(Page.Chats);
            Paint(window);
            CheckReading(near, "returning from Home with another message", 2);
            window.MouseMove(point);
            window.MouseWheel(point, new Vector(0, -80));
            CheckLatest(seq - 1);
            Receive(slot, seq++);
            CheckLatest(seq - 1);
            Console.WriteLine($"PASS Channel {slot} follows the remeasured end after catching up from Home");
        }
    }
}
