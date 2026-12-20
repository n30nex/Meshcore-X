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

    public static void Run(MainWindow window, MainWindowViewModel main)
    {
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
                    Timestamp = stamp, SortDate = stamp * 1000L, CreatedAt = stamp * 1000L, IsRead = true });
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
            Paint(window);
            timer.Stop();
            var view = Named<ScrollViewer>("Scroller");
            var list = Named<ItemsControl>("MessageList");
            var last = list.ContainerFromIndex(list.ItemCount - 1);
            var bottom = last?.TranslatePoint(new Point(0, last.Bounds.Height), view)?.Y;
            var count = list.GetRealizedContainers().Count();
            maxRows = Math.Max(maxRows, count);
            Console.WriteLine($"{description} {timer.Elapsed.TotalMilliseconds:F1} ms (handler {handler:F1} ms), rows {count}/{list.ItemCount}, end {bottom:F1}/{view.Viewport.Height:F1}");
            if (main.Chats.Active?.Key != $"ch:{slot}" || list.ItemCount != 200 || !InView($"bench{slot}-239") ||
                bottom is null || bottom > view.Viewport.Height + 2 || bottom < view.Viewport.Height - 32)
                throw new InvalidOperationException("Expected the latest message at the bottom of the selected channel");
            return timer.Elapsed.TotalMilliseconds;
        }

        Select(0);
        Paint(window);
        Measure("First Chats", () => main.Navigate(Page.Chats), 0);
        var initial = Named<ScrollViewer>("Scroller");
        bool reused = true;
        var switches = new List<double>();
        var returns = new List<double>();
        for (int i = 0; i < 4; i++)
        {
            var slot = i % 2 == 0 ? 2 : 0;
            switches.Add(Measure("Switch channel", () => Select(slot), slot));
            main.Navigate(Page.Home);
            Paint(window);
            returns.Add(Measure("Return to Chats", () => main.Navigate(Page.Chats), slot));
            reused &= initial == Named<ScrollViewer>("Scroller");
        }
        static double Median(List<double> values)
        {
            values.Sort();
            return (values[1] + values[2]) / 2;
        }
        Console.WriteLine($"Median switch {Median(switches):F1} ms, median return {Median(returns):F1} ms");
        Check(reused && maxRows is > 0 and < 40, "Navigation reuses one viewport and bounds the number of realized rows");
        // Exercise actual context requests without invoking any message command.
        foreach (var slot in new[] { 0, 2 })
        {
            var target = main.Chats.Active!.Messages.Single(m => m.Id == $"bench{slot}-239");
            var row = Named<ItemsControl>("MessageList").GetVisualDescendants().OfType<Grid>()
                .Single(g => g.Name == "Row" && g.DataContext == target);
            Check(row.ContextMenu is null, $"Channel {slot} defers its message menu until requested");
            var bubble = row.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("bubble"));
            var point = bubble.TranslatePoint(new Point(4, bubble.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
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
        main.Chats.Selected = null;
        Paint(window);
        Check(!window.GetVisualDescendants().OfType<TextBox>().Any(c => c.Name == "Composer" && c.IsEffectivelyVisible),
            "Closing the conversation hides the composer");
        ChatReadingChecks.Run(window, main, Check);
    }
}
