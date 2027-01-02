using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class ChatTabChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main)
    {
        var bar = window.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "TabBar");
        var chats = main.NavItems.Single(n => n.Page == Page.Chats);
        var tab = bar.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext == chats);
        var icon = tab.GetVisualDescendants().OfType<PathIcon>().Single(i => i.Classes.Contains("navGlyph"));

        var glyph = icon.GetVisualDescendants().OfType<XcanGlyph>().Single();
        if (glyph.Ink == null || glyph.Data == null || glyph.Bounds.Width <= 0 ||
            glyph.Bounds.Height <= 0 || glyph.IsHitTestVisible)
            throw new InvalidOperationException("Chats needs a visible, non-interactive vector icon");
        var before = icon.Bounds;
        var duotone = glyph.Duotone;
        try
        {
            icon.Resources["Xcan.Duotone"] = !duotone;
            ChatNavigationChecks.Paint(window);
            if (glyph.Duotone == duotone || icon.Bounds != before)
                throw new InvalidOperationException("Changing icon style must update the existing glyph in place");
        }
        finally
        {
            icon.Resources.Remove("Xcan.Duotone");
            ChatNavigationChecks.Paint(window);
        }
        if (glyph.Duotone != duotone)
            throw new InvalidOperationException("The navigation glyph did not resume the app icon style");
        Console.WriteLine("PASS Navigation changes icon style without resizing its hit target");

        var list = window.GetVisualDescendants().OfType<ChatsView>().Single();
        if (list.PreparedThread is not { DataContext: null } ready || ready.IsAttachedToVisualTree() ||
            ready.FindControl<ScrollViewer>("Scroller") is not { Viewport.Height: > 0 } ||
            ready.FindControl<MessageRows>("MessageList") is not { ItemsSource: null, ItemCount: 0, PreparedRowCount: > 0 and <= 6 } ||
            main.Chats.Active != null)
            throw new InvalidOperationException("Home must leave prepared chat controls detached and unbound");
        Console.WriteLine("PASS Home measures the chat viewport and releases its placeholder without selecting a chat");

        void ClickIcon(bool collapsed = false)
        {
            // The missed mouse click was just below and left of the glyph centre.
            var point = icon.TranslatePoint(new Point(icon.Bounds.Width / 2 - 2, icon.Bounds.Height / 2 + 4), window)!.Value;
            window.MouseMove(point);
            if (window.InputHitTest(point) is not Grid grid || grid.DataContext != chats)
                throw new InvalidOperationException("Chats decoration intercepted the tab hit area");
            if (!collapsed && ToolTip.GetTip(grid) != null)
                throw new InvalidOperationException("A labelled tab should not open a duplicate hover popup");
            if (collapsed)
            {
                if (!Equals(ToolTip.GetTip(grid), chats.Label))
                    throw new InvalidOperationException("Icon-only Chats needs its accessible hint");
                ToolTip.SetIsOpen(grid, true);
                ChatNavigationChecks.Paint(window);
                if (window.InputHitTest(point) != grid)
                    throw new InvalidOperationException("Chats hint covered the tab");
            }
            window.MouseDown(point, MouseButton.Left);
            var opened = main.CurrentPage == main.Chats;
            window.MouseUp(point, MouseButton.Left);
            ChatNavigationChecks.Paint(window);
            if (!opened || main.CurrentPage != main.Chats || bar.SelectedItem != chats)
                throw new InvalidOperationException("Chats should open on mouse down and stay selected through mouse up");
        }

        ClickIcon();
        ClickIcon();
        main.Navigate(Page.Home);
        ChatNavigationChecks.Paint(window);
        Console.WriteLine("PASS First and repeated clicks on the Chats icon select the correct tab");
        main.NavCollapsed = true;
        ChatNavigationChecks.Paint(window);
        ClickIcon(collapsed: true);
        main.NavCollapsed = false;
        main.Navigate(Page.Home);
        ChatNavigationChecks.Paint(window);
        Console.WriteLine("PASS Icon-only tab hints leave the Chats hit area clickable");
    }
}
