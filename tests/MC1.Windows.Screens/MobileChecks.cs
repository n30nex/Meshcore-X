using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal sealed class MobileChecks(MainWindow window, MainWindowViewModel main, Action<int> pump,
    Action<bool, string> check, Action<string> capture)
{
    private T Named<T>(string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private void Resize(int width, int height)
    {
        window.Width = width;
        window.Height = height;
        pump(140);
    }

    private void Tap(Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        window.MouseMove(new Point(4, 4));
        pump(160);
    }

    private ListBoxItem Tab(Page page) =>
        Named<ListBox>("TabBar").GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is NavItem n && n.Page == page);

    public void Contact()
    {
        Resize(520, 720);
        check(Named<Button>("BackToContacts").IsEffectivelyVisible && !Named<Control>("DirectoryPane").IsEffectivelyVisible,
            "Narrow windows give the selected contact a full-width profile");
        capture("mobile-contact");
        Tap(Named<Button>("BackToContacts"));
        check(Named<Control>("DirectoryPane").IsEffectivelyVisible, "Back returns to the contact directory");
        Resize(1280, 820);
    }

    public void Thread()
    {
        Resize(520, 820);
        check(!Named<Control>("ChatListPane").IsEffectivelyVisible && Named<Button>("CloseReception").IsEffectivelyVisible,
            "Narrow reception expands into the thread area");
        capture("mobile-reception");
        Tap(Named<Button>("CloseReception"));
        check(main.Chats.Active is { InspectionOpen: false } && Named<Button>("BackToChats").IsEffectivelyVisible,
            "Close returns to the narrow conversation");
        var send = Named<Button>("SendButton");
        var bar = Named<ListBox>("TabBar");
        check(send.IsEffectivelyVisible && send.Bounds.Height >= 40 &&
            send.TranslatePoint(new Point(0, send.Bounds.Height), window)!.Value.Y < bar.TranslatePoint(default, window)!.Value.Y,
            "Dock stays below the composer");
        capture("mobile-thread");
        var tabs = bar.GetVisualDescendants().OfType<ListBoxItem>().ToList();
        check(tabs.Count == main.NavItems.Count && tabs.All(i => i.Bounds.Width >= 44 && i.Bounds.Height >= 44),
            "Tab targets span at least 44 logical pixels");
        Tap(Named<Button>("BackToChats"));
        check(main.Chats.Active == null && Named<Control>("ChatListPane").IsEffectivelyVisible, "Chat back opens the channel list");
        capture("mobile-chats");
        main.Chats.OpenByKeyForce("ch:2");
        pump(140);
        Tap(Tab(Page.Map));
        check(main.CurrentPage == main.Map, "Touch navigation opens Map");
        Resize(520, 540);
        var show = Named<ToggleButton>("ShowTools");
        Tap(show);
        check(show.IsChecked == false, "Map tools collapse to expose the map");
        Tap(show);
        check(show.IsChecked == true, "Map tools reopen");
        capture("mobile-map");
        Tap(Tab(Page.Chats));
        check(main.Chats.Active != null && main.CurrentPage == main.Chats, "Returning to Chats keeps the current thread");
        Tap(Tab(Page.Chats));
        check(main.Chats.Active == null && Named<Control>("ChatListPane").IsEffectivelyVisible, "A second tap on Chats steps back to its list");
        Resize(1280, 820);
    }

    public void Settings()
    {
        Resize(520, 640);
        check(Named<Control>("CompactCategory").IsEffectivelyVisible && Named<Control>("SettingSearch").IsEffectivelyVisible,
            "Narrow settings keep category and search available");
        capture("mobile-settings");
        Resize(1280, 820);
    }
}
