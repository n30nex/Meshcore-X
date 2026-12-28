using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Models;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class BadgeStabilityChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump)
    {
        window.Width = 1282;
        main.OpenConversation("ch:2");
        var chat = main.Chats.Active!;
        // Let the initial local scan finish before supplying a display-only count.
        for (var i = 0; i < 80 && (chat.BeaconBusy ||
             !chat.Messages.Any(m => m.Id == "m3" && m.ShowReceptionBadge)); i++) pump(50);
        var other = chat.Messages.Single(m => m.Id == "m3");
        var sent = MessageItemViewModel.From(new MessageRecord
        {
            Id = "hover-sent", RadioId = "demo", ChannelIndex = 2, Text = "Can you hear me here?",
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Direction = (int)MessageDirection.Outgoing,
            Status = (int)MessageStatus.Sent, IsRead = true
        }, chat);
        sent.RepeatCount = 2;
        chat.Messages.Add(sent);

        Rect Bounds(Control c) => new(c.TranslatePoint(default, window)!.Value, c.Bounds.Size);
        foreach (var expanded in new[] { false, true })
        {
            window.MouseMove(new Point(1, 1));
            chat.OpenReceptionCommand.Execute(other);
            for (var i = 0; i < 80 && chat.Reception == null; i++) pump(50);
            ChatNavigationChecks.Paint(window);
            if (chat.InspectedMessage != other || chat.Reception == null)
                throw new InvalidOperationException("Expected the seeded packet in the reception panel");
            if (sent.DetailsExpanded != expanded) sent.ToggleDetails();
            sent.ReceptionBadge = new("14 Beacon stations", "Reception report", Matched: true, Count: 14);
            ChatNavigationChecks.Paint(window);
            var row = window.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "Row" && g.DataContext == sent);
            var badge = row.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("reception"));
            var bubble = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("bubble"));
            var actions = row.GetVisualDescendants().OfType<ContentControl>().Single(c => c.Classes.Contains("hoverActions"));
            var before = Bounds(badge);
            var message = Bounds(bubble);
            if (actions.IsVisible || before.Width <= 0 || before.Height <= 0)
                throw new InvalidOperationException("Expected a visible badge before entering the sent row");
            window.MouseMove(before.Center);
            ChatNavigationChecks.Paint(window);
            if (!actions.IsEffectivelyVisible || !badge.IsPointerOver || Bounds(badge) != before || Bounds(bubble) != message)
                throw new InvalidOperationException("Hovering a sent message moved the reception target");
            window.MouseDown(before.Center, MouseButton.Left);
            window.MouseUp(before.Center, MouseButton.Left);
            pump(100);
            if (chat.InspectedMessage != sent || sent.DetailsExpanded != expanded)
                throw new InvalidOperationException("First click at the original position missed the sent packet");
            Console.WriteLine($"PASS Sent badge stays under the pointer and opens on first click (expanded={expanded})");
        }
    }
}
