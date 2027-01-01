using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;
using MeshCore;

internal static class ChatReadingChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<bool, string> check, int minimumRows)
    {
        var db = AppHost.Core.Db;
        db.UpsertChannel(new() { RadioId = "demo", Name = "#reading", Idx = 3, Secret = ChannelSecrets.HashSecret("#reading") });
        var now = DateTimeOffset.UtcNow.AddHours(-1);
        for (int i = 0; i < 38; i++)
        {
            var stamp = (uint)now.AddSeconds(i).ToUnixTimeSeconds();
            db.SaveMessage(new() { RadioId = "demo", ChannelIndex = 3, Id = $"read{i}", SenderName = "Trail",
                Text = $"Reading row {i}", Timestamp = stamp, SortDate = stamp * 1000L, CreatedAt = stamp * 1000L, IsRead = true });
        }

        ScrollViewer Viewer() => window.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(v => v.Name == "Scroller" && v.DataContext == main.Chats.Active);
        (string Id, double Top) FirstVisible()
        {
            var viewport = Viewer();
            var list = viewport.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
            return list.GetRealizedContainers()
                .Select(c => (Id: ((MessageItemViewModel)c.DataContext!).Id, Top: c.TranslatePoint(default, viewport)!.Value.Y, c.Bounds.Height))
                .Where(r => r.Top + r.Height > 0 && r.Top < viewport.Viewport.Height)
                .OrderBy(r => r.Top).Select(r => (r.Id, r.Top)).First();
        }
        void Open(string key)
        {
            main.Chats.OpenByKeyForce(key);
            ChatNavigationChecks.Paint(window);
        }
        Open("ch:3");
        var chat = main.Chats.Active!;
        chat.OpenReceptionCommand.Execute(chat.Messages[15]);
        ChatNavigationChecks.Paint(window);
        var view = Viewer();
        view.Offset = new Vector(0, 415);
        ChatNavigationChecks.Paint(window);
        var before = FirstVisible();
        var offset = view.Offset.Y;
        check(offset > 300 && chat.InspectionOpen, "Long channel opens with selected message");
        var list = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
        var prepared = 0;
        void CountRow(object? sender, ContainerPreparedEventArgs e) => prepared++;
        list.ContainerPrepared += CountRow;
        Open("ch:2");
        list.ContainerPrepared -= CountRow;
        // The workspace demo has a short #ykf thread. The navigation fixture
        // uses a long one to catch accidental realization of the entire page.
        check(list.ItemCount >= minimumRows && prepared is > 0 and < 60,
            $"Leaving a short chat with the packet panel open prepares only visible pages ({prepared}/{list.ItemCount})");
        var saved = chat.ReadingPosition;
        Open("ch:3");
        var restored = main.Chats.Active?.InspectedMessage;
        // The virtual panel estimates the height of off-screen rows. Check the actual
        // message and its on-screen location instead of the estimated scrollbar offset.
        var after = FirstVisible();
        check(main.Chats.Active?.InspectedMessage is { Id: "read15", IsHighlighted: true }
            && after.Id == before.Id && Math.Abs(after.Top - before.Top) <= 2,
            $"Switching chats restores selected packet and reading position (saved {saved?.Id}@{saved?.Top:0.#}, " +
            $"packet {saved?.SelectedId} → {restored?.Id}, row {before} → {after})");
        Open("ch:2");
        main.Chats.OpenSearchResult("ch:3", "read33");
        ChatNavigationChecks.Paint(window);
        check(main.Chats.Active is { SearchMatch.Id: "read33", InspectionOpen: false }
            && Viewer().Offset.Y > offset + 100, "An explicit search overrides a saved selection");
        Viewer().ScrollToEnd();
        ChatNavigationChecks.Paint(window);
        Open("ch:2");
        Open("ch:3");
        view = Viewer();
        check(view.Extent.Height - view.Offset.Y - view.Viewport.Height < 2
            && main.Chats.Active?.InspectionOpen == false, "Following the end clears stale reading positions");

        if (minimumRows < 150) return;

        // Opening at the unread divider differs from scrolling there manually.
        // Moving that divider on the next arrival changes the virtual row heights.
        Open("ch:2");
        main.Chats.ReadingPositions.Clear();
        void Receive(int n)
        {
            var stamp = now.AddSeconds(n).ToUnixTimeSeconds();
            var read = AppHost.Core.Messages.IsSeenOnArrival("ch:3");
            db.SaveMessage(new() { RadioId = "demo", ChannelIndex = 3, Id = $"boundary{n}",
                SenderName = $"Station {n % 3}", Text = n % 3 == 1 ? "One\nTwo\nThree" : $"Row {n}",
                Timestamp = stamp, CreatedAt = stamp * 1000, SortDate = stamp * 1000, IsRead = read });
            if (!read) db.IncrementChannelUnread("demo", 3, false);
        }
        for (int i = 40; i < 52; i++) Receive(i);
        Open("ch:3");
        chat = main.Chats.Active!;
        view = Viewer();
        var boundary = FirstVisible();
        double? BubbleTop()
        {
            var rows = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
            var first = chat.Messages.Single(m => m.Id == "boundary40");
            return rows.ContainerFromIndex(chat.Messages.IndexOf(first))?.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("bubble")).TranslatePoint(default, view)?.Y;
        }
        var textTop = BubbleTop();
        check(textTop.HasValue && chat.HasNewDivider && !AppHost.Core.Messages.IsSeenOnArrival(chat.Key) &&
              view.Extent.Height - view.Offset.Y > view.Viewport.Height + 10, "Unread line opens above the latest row");
        var jump = view.FindAncestorOfType<ConversationView>()!.FindControl<Button>("JumpButton")!;
        for (int i = 52; i <= 54; i++)
        {
            Receive(i);
            chat.LoadMessages();
            if (i == 54)
            {
                // Leave before the arrival's queued layout pass has run.
                Open("ch:2");
                var returningList = Viewer().GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
                var bound = new List<int>();
                void Track(object? sender, ContainerPreparedEventArgs e) => bound.Add(e.Index);
                returningList.ContainerPrepared += Track;
                try { Open("ch:3"); }
                finally { returningList.ContainerPrepared -= Track; }
                chat = main.Chats.Active!;
                var divider = chat.Messages.IndexOf(chat.Messages.Single(m => m.ShowNewDivider));
                check(bound.Count > 0 && Math.Abs(bound[0] - divider) <= 6,
                    "Returning to an unread chat starts near the saved line instead of binding the tail first");
                view = Viewer();
                jump = view.FindAncestorOfType<ConversationView>()!.FindControl<Button>("JumpButton")!;
            }
            ChatNavigationChecks.Paint(window);
            var held = FirstVisible();
            var textNow = BubbleTop();
            check(textTop is double y && textNow is double y2 && Math.Abs(y2 - y) <= 2 &&
                  chat.Messages.Single(m => m.ShowNewDivider).Id == "boundary40",
                $"Unread bubble stays in place during arrival {i} and channel changes ({textTop} → {textNow})");
            check(held.Id == boundary.Id && Math.Abs(held.Top - boundary.Top) <= 2 &&
                  AppHost.Core.Messages.UnreadCount(chat.Key) == i - 51 && jump.IsEffectivelyVisible,
                $"Arrival while reading the unread line keeps the same row and pending count ({boundary} → {held})");
        }
        jump.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        ChatNavigationChecks.Paint(window);
        Receive(55);
        chat.LoadMessages();
        ChatNavigationChecks.Paint(window);
        check(view.Extent.Height - view.Offset.Y - view.Viewport.Height <= 1 && !jump.IsEffectivelyVisible &&
              !AppHost.Core.Messages.IsUnread(chat.Key) && chat.Messages[^1].Id == "boundary55",
              "Jumping from the unread line clears the count and follows the next arrival");

        // On a short window, timing a packet between selection and the first
        // completed layout must not move the target to the newer divider.
        var originalSize = (window.Width, window.Height);
        window.Width = 1060;
        window.Height = 636;
        Open("ch:2");
        main.Chats.ReadingPositions.Clear();
        for (int i = 56; i < 64; i++) Receive(i);
        main.Chats.OpenByKeyForce("ch:3");
        chat = main.Chats.Active!;
        Receive(64);
        chat.LoadMessages();
        ChatNavigationChecks.Paint(window);
        view = Viewer();
        var start = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
        var firstUnread = start.ContainerFromIndex(chat.Messages.Count - 9);
        var top = firstUnread?.TranslatePoint(default, view)?.Y;
        check(firstUnread?.DataContext is MessageItemViewModel { Id: "boundary56", ShowNewDivider: true } &&
              top is >= 0 and < 100 &&
              AppHost.Core.Messages.UnreadCount(chat.Key) == 1 && !AppHost.Core.Messages.IsSeenOnArrival(chat.Key),
            $"A packet during first layout keeps the original unread page in a short window (top {top}, " +
            $"pending {AppHost.Core.Messages.UnreadCount(chat.Key)})");
        view.FindAncestorOfType<ConversationView>()!.FindControl<Button>("JumpButton")!
            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        (window.Width, window.Height) = originalSize;
        ChatNavigationChecks.Paint(window);

        // A single short unread message fits. It must not leave an invisible
        // reading anchor or stop the next packet from following the end.
        Open("ch:2");
        Receive(65);
        Open("ch:3");
        view = Viewer();
        chat = main.Chats.Active!;
        check(AppHost.Core.Messages.IsSeenOnArrival(chat.Key) && !AppHost.Core.Messages.IsUnread(chat.Key) &&
              view.Extent.Height - view.Offset.Y - view.Viewport.Height <= 1 &&
              !view.FindAncestorOfType<ConversationView>()!.FindControl<Button>("JumpButton")!.IsEffectivelyVisible,
              "A short unread tail opens caught up without a stale jump button");

        // Start a caught-up switch independently of the earlier search anchor.
        main.Chats.ReadingPositions.Clear();
        db.ClearChannelUnread("demo", 2);
        // A short, caught-up thread used to prepare a second page near its old
        // offset on every return to a longer channel. Check work, not wall time.
        var indices = new List<int>();
        void TrackPage(object? sender, ContainerPreparedEventArgs e) => indices.Add(e.Index);
        list.ContainerPrepared += TrackPage;
        Open("ch:2");
        list.ContainerPrepared -= TrackPage;
        check(indices.Count > 0 && indices.All(i => i >= list.ItemCount - 30) &&
              list.ContainerFromIndex(list.ItemCount - 1) != null,
            $"A plain channel switch prepares only the end of the longer thread ({string.Join(",", indices)})");

        var longer = main.Chats.Active!;
        var selected = longer.Messages[^12];
        longer.OpenReceptionCommand.Execute(selected);
        ChatNavigationChecks.Paint(window);
        view = Viewer();
        view.Offset = new Vector(0, view.Extent.Height - view.Viewport.Height - 950);
        ChatNavigationChecks.Paint(window);
        var location = FirstVisible();
        Open("ch:3");
        indices.Clear();
        list.ContainerPrepared += TrackPage;
        Open("ch:2");
        list.ContainerPrepared -= TrackPage;
        var returned = FirstVisible();
        check(main.Chats.Active?.InspectedMessage?.Id == selected.Id && location.Id == returned.Id &&
              Math.Abs(location.Top - returned.Top) <= 2 && indices.Count is > 0 and < 40 &&
              indices.All(i => i > list.ItemCount / 2),
            $"A docked packet returns to its own page and reading position ({location} → {returned}, rows {string.Join(",", indices)})");
        main.Chats.Active!.CloseInspectionCommand.Execute(null);
        Open("ch:3");
    }
}
