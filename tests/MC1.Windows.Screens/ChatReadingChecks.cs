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
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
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
        void Open(string key)
        {
            main.Chats.OpenByKeyForce(key);
            pump(180);
        }
        Open("ch:3");
        var chat = main.Chats.Active!;
        chat.OpenReceptionCommand.Execute(chat.Messages[15]);
        pump(200);
        var view = Viewer();
        view.Offset = new Vector(0, 415);
        pump(120);
        var offset = view.Offset.Y;
        check(offset > 300 && chat.InspectionOpen, "Long channel opens with selected message");
        Open("ch:2");
        var saved = chat.ReadingPosition;
        Open("ch:3");
        var restored = main.Chats.Active?.InspectedMessage;
        check(main.Chats.Active?.InspectedMessage is { Id: "read15", IsHighlighted: true }
            && Math.Abs(Viewer().Offset.Y - offset) <= 2,
            $"Switching chats restores selected packet and reading position (saved {saved?.Id}@{saved?.Top:0.#}, " +
            $"packet {saved?.SelectedId} → {restored?.Id}, highlighted {restored?.IsHighlighted}, offset {offset:0.#} → {Viewer().Offset.Y:0.#})");
        Open("ch:2");
        main.Chats.OpenSearchResult("ch:3", "read33");
        pump(200);
        check(main.Chats.Active is { SearchMatch.Id: "read33", InspectionOpen: false }
            && Viewer().Offset.Y > offset + 100, "An explicit search overrides a saved selection");
        Viewer().ScrollToEnd();
        pump(100);
        Open("ch:2");
        Open("ch:3");
        view = Viewer();
        check(view.Extent.Height - view.Offset.Y - view.Viewport.Height < 2
            && main.Chats.Active?.InspectionOpen == false, "Following the end clears stale reading positions");
    }
}
