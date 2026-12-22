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
    }
}
