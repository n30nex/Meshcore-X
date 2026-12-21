using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class HomeDashboardChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        var home = window.GetVisualDescendants().OfType<HomeView>().Single();
        var settings = AppHost.Core.Settings.Current;
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            pump(70);
        }
        T Find<T>(string name) where T : Control => home.FindControl<T>(name)!;
        Grid Row(string id) => home.GetVisualDescendants().OfType<Grid>()
            .Single(g => g.Classes.Contains("widgetRow") && g.DataContext is HomeEditorRow row && row.Id == id);
        Point Handle(string id) => Row(id).TranslatePoint(new Point(16, 20), window)!.Value;
        check(main.Home.Traffic.Length > 0 && main.Home.Reception.Length > 0, "Local health uses existing activity readings");
        Click(Find<Button>("CustomizeHome"));
        check(Find<Border>("Editor").IsEffectivelyVisible, "Open the Home layout editor");
        var from = Handle("chats");
        var to = Handle("overview");
        window.MouseMove(from);
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(to);
        window.MouseUp(to, MouseButton.Left);
        pump(120);
        check(settings.HomeOrder?.First() == "chats", "Drag a card to the first slot");
        Click(Row("chats").Children.OfType<Button>().Last());
        check(settings.HomeOrder?.First() == "overview", "Reorder Home with the touch control");
        Click(Row("map").Children.OfType<Button>().First());
        check(settings.CollapsedWidgets?.Contains("map") == true && !Find<StackPanel>("MapCard").IsAttachedToVisualTree(),
            "Collapsing the map detaches its surfaces");
        Click(Find<Button>("ResetHome"));
        check(settings.HomeOrder!.SequenceEqual(HomeDashboard.Defaults) && Find<StackPanel>("MapCard").IsAttachedToVisualTree(),
            "Reset restores the Home layout and map");
        Click(Find<Button>("CustomizeHome"));

        // The offline fixture heard Pine Ridge every half hour. It counts once,
        // even if the app missed several such returns during this absence.
        var radio = AppHost.Core.RadioId!;
        main.Home.RememberAway();
        settings.LastForeground![radio] = DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeMilliseconds();
        main.OnWindowActivated();
        var until = DateTime.UtcNow.AddSeconds(8);
        while (!main.Home.ShowAway && DateTime.UtcNow < until) pump(30);
        check(main.Home.ShowAway && main.Home.AwayRepeaters.Contains("Pine Ridge"),
            "Resuming a visible desktop reports repeaters heard again");
        main.Home.DismissAwayCommand.Execute(null);
        check(!main.Home.ShowAway, "Dismiss the away summary without reading chats");
        settings.LastForeground.Remove(radio);
    }
}
