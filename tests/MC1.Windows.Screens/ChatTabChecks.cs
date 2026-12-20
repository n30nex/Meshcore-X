using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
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

        void ClickIcon()
        {
            // The missed mouse click was just below and left of the glyph centre.
            var point = icon.TranslatePoint(new Point(icon.Bounds.Width / 2 - 2, icon.Bounds.Height / 2 + 4), window)!.Value;
            window.MouseMove(point);
            if (window.InputHitTest(point) is not Grid grid || grid.DataContext != chats)
                throw new InvalidOperationException("Chats decoration intercepted the tab hit area");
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
    }
}
