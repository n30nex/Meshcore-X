using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class InterfaceScaleChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            pump(100);
        }
        var settings = main.Settings;
        main.ConnectionOpen = true;
        pump(50);
        Press(Key.Escape);
        check(!main.ConnectionOpen, "Escape dismisses connection panel");
        main.ConnectionOpen = true;
        pump(50);
        Press(Key.K, RawInputModifiers.Control);
        check(!main.ConnectionOpen && main.Search.IsOpen, "Ctrl+K replaces connection panel with search");
        Press(Key.Escape);
        settings.SearchQuery = "interface size";
        check(settings.SearchResults.FirstOrDefault()?.Id == "InterfaceScale", "Interface size is searchable");
        settings.ShowSetting("InterfaceScale");
        pump(100);

        var shell = window.GetVisualDescendants().OfType<ShellView>().Single();
        var original = settings.InterfaceScale;
        var font = settings.ChatFontSize;
        var compact = settings.CompactLayout;
        var width = window.Width;
        var height = window.Height;
        foreach (var choice in settings.InterfaceScales)
        {
            settings.InterfaceScale = choice;
            pump(90);
            check(AppHost.Core.Settings.Current.FontScale == choice.Factor &&
                Math.Abs(shell.Bounds.Width * choice.Factor - window.ClientSize.Width) < 3,
                $"Workspace reflows at {choice.Label}");
        }
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        pump(120);
        check(shell.Bounds.Width >= window.MinWidth - 1 && settings.ScaleHint.Length > 0 &&
            settings.InterfaceScale.Factor == 1.25, "Small windows retain the preferred interface size");
        window.Width = width;
        window.Height = height;
        pump(120);
        check(settings.ScaleHint.Length == 0 && Math.Abs(shell.Bounds.Width * 1.25 - window.ClientSize.Width) < 3,
            "Restoring window dimensions reapplies the preferred scale");
        settings.InterfaceScale = original;
        pump(100);
        check(settings.ChatFontSize == font && settings.CompactLayout == compact,
            "Interface size preserves chat size and density preferences");
    }
}
