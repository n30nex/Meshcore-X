using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows;
using MC1.Windows.Controls;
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
        pump(40);
        if (control is ListBoxItem tab && (window.InputHitTest(point) as Control)?.DataContext != tab.DataContext)
            throw new InvalidOperationException($"Dock hit target obscured at {point}");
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
        main.Navigate(Page.Tools);
        pump(150);
        var picker = Named<ComboBox>("ToolPicker");
        check(picker.IsEffectivelyVisible && !Named<Control>("ToolList").IsEffectivelyVisible,
            "A narrow Tools page has a single compact picker");
        picker.SelectedItem = main.Tools.Items.Single(item => item.Id == "los");
        check(main.Tools.Current == main.Tools.LineOfSight, "The compact tool selector opens the chosen tool");
        Resize(1280, 820);
        check(!picker.IsEffectivelyVisible && Named<Control>("ToolList").IsEffectivelyVisible
            && main.Tools.Current == main.Tools.LineOfSight, "Widening Tools keeps the current tool");
        main.Navigate(Page.Contacts);
    }

    public void Horizon()
    {
        var sky = window.GetVisualDescendants().OfType<CanadaverseHorizon>().Single();
        var settings = main.Settings;
        var preference = AppHost.SystemAnimationsEnabled;
        check(sky.Mode == WorkspaceBackdrop.Horizon && !sky.IsHitTestVisible, "Horizon is decorative and enabled by default");
        try
        {
            settings.BackgroundIndex = 2;
            pump(50);
            check(!sky.HorizonRunning && sky.Mode == WorkspaceBackdrop.Glass &&
                AppHost.Core.Settings.Current.BackgroundStyle == sky.Mode, "Glass waves stops the timer and saves the preference");
            AppHost.SystemAnimationsEnabled = () => false;
            settings.BackgroundIndex = 0;
            pump(50);
            check(!sky.HorizonRunning && sky.Mode == WorkspaceBackdrop.Horizon, "Windows reduced motion keeps the solar scene still");
            settings.BackgroundIndex = 1;
            pump(50);
            check(!sky.HorizonRunning && sky.Mode == WorkspaceBackdrop.Still, "Still horizon renders without an animation clock");
            AppHost.SystemAnimationsEnabled = () => true;
            settings.BackgroundIndex = 0;
            pump(100);
            check(sky.HorizonRunning == window.IsActive, "Playback follows foreground activation");
            var saver = settings.LowPowerMode;
            try
            {
                settings.LowPowerMode = true;
                sky.YieldForInput();
                pump(80);
                check(!sky.HorizonRunning && !MC1.Windows.Services.Appearance.MotionEnabled,
                    "Input cannot wake low-power scenery");
            }
            finally { settings.LowPowerMode = saver; }
            pump(80);
            check(sky.HorizonRunning == window.IsActive, "Restoring motion resumes only in the active window");
            var testSky = new CanadaverseHorizon();
            check(testSky.TryAdvanceFrame(42) && !testSky.TryAdvanceFrame(250) && testSky.TryAdvanceFrame(292),
                "Horizon skips a late frame and resumes on the next regular tick");
            check(CanadaverseHorizon.CanPlay(sky.Mode, Page.Chats, true, true, false) &&
                !CanadaverseHorizon.CanPlay(sky.Mode, Page.Map, true, true, false) &&
                !CanadaverseHorizon.CanPlay(sky.Mode, Page.Chats, true, false, false) &&
                !CanadaverseHorizon.CanPlay(sky.Mode, Page.Chats, false, true, false) &&
                !CanadaverseHorizon.CanPlay(sky.Mode, Page.Chats, true, true, true),
                "Covered, minimized, hidden and inactive workspaces suspend the horizon");
            settings.SearchQuery = "animated background";
            check(settings.SearchResults.Any(s => s.Id == "BackgroundStyle"), "Background is searchable");
            settings.SearchQuery = "";
        }
        finally
        {
            AppHost.SystemAnimationsEnabled = preference;
            sky.Sample(2);
        }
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
        if (Environment.GetEnvironmentVariable("XCAN_HORIZON_FRAMES") is { Length: > 0 } dir)
        {
            var sky = window.GetVisualDescendants().OfType<CanadaverseHorizon>().Single();
            Directory.CreateDirectory(dir);
            for (int frame = 0; frame < 144; frame++)
            {
                sky.Sample(frame / 24d);
                pump(5);
                using var shot = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing demo frame");
                shot.Save(Path.Combine(dir, $"horizon-{frame:000}.png"));
            }
            sky.Sample(2);
        }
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
