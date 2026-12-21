using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class CartoChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<string> shot)
    {
        int count = 0;
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            count++;
        }
        T Find<T>(string name) where T : Control =>
            window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
        var shell = window.GetVisualDescendants().OfType<ShellView>().Single();
        var vm = main.Carto;
        var settings = AppHost.Core.Settings;
        Check(!vm.ShowHome && !vm.ShowChats && !vm.Wallpaper, "No map without a region");
        settings.Update(s => s.BeaconRegion = "ykf");
        pump(120);
        if (!CartoViewModel.Available)
        {
            Check(!vm.Active && !vm.ShowHome && !vm.ShowChats && !main.Settings.HasCarto, "Preview only");
            Console.WriteLine("Carto disabled outside Windows preview");
            return;
        }
        Check(vm.Region == "YKF" && vm.Latitude is > 43 and < 44 && vm.Longitude is > -81 and < -80, "Public centre");
        Check(vm.ShowHome && Find<CartoMiniView>("HomeMini").IsEffectivelyVisible, "Home card");
        Check(!Find<MapControl>("RecentActivityMap").IsEffectivelyVisible && !vm.Wallpaper, "One foreground card");
        var mini = Find<CartoMiniView>("HomeMini").GetVisualDescendants().OfType<CartoSurface>().Single();
        Check(mini.Region == "YKF" && mini.LayerId == main.Map.LayerId, "Region and map style");
        foreach (int i in new[] { 1, 2, 3, 0, 2 })
        {
            vm.RouteIndex = i;
            pump(45);
            Check(mini.Hours == new[] { 0, 1, 6, 24 }[i] && settings.Current.CartoRouteHours == mini.Hours, "Routes");
        }
        vm.Paused = true;
        main.Settings.BackgroundIndex = (int)WorkspaceBackdrop.Carto;
        pump(80);
        var wall = Find<CartoSurface>("CartoBackground");
        Check(wall.IsEffectivelyVisible && !wall.IsHitTestVisible && wall.Paused && mini.Paused, "Silent wallpaper");
        vm.Paused = false;
        shot("carto-home");
        main.Settings.CartoHome = false;
        pump(120);
        Check(!vm.ShowHome && !mini.IsEffectivelyVisible, "Return to Local activity");
        window.Width = 1280;
        window.Height = 900;
        main.Navigate(Page.Chats);
        pump(150);
        var chatMini = Find<Border>("ChatMini");
        Check(chatMini.IsEffectivelyVisible && chatMini.GetVisualDescendants().OfType<CartoSurface>().Single().Hours == 6,
            "Shared route setting in spare space");
        shot("carto-chats");
        shell.OpenCarto();
        pump(100);
        Check(shell.CartoOpen && !vm.Active && !chatMini.IsEffectivelyVisible && !wall.IsEffectivelyVisible, "Only full view");
        shell.CartoEscape();
        pump(90);
        Check(!shell.CartoOpen && vm.Active && main.IsChatsShown && chatMini.IsEffectivelyVisible, "Return to Chats");
        main.Settings.CartoChats = false;
        pump(80);
        Check(!chatMini.IsVisible, "Chat card preference");
        main.Settings.CartoChats = true;
        window.Width = 680;
        pump(120);
        Check(!chatMini.IsVisible, "No card in compact mode");
        window.Width = 1250;
        main.Navigate(Page.Map);
        pump(120);
        Check(Find<Button>("LiveCarto").IsEffectivelyVisible, "Map option");
        var layer = main.Map.LayerId;
        shell.OpenCarto();
        pump(90);
        Check(shell.CartoOpen, "Full view from Map");
        main.Navigate(Page.Home);
        pump(90);
        Check(!shell.CartoOpen && main.Map.LayerId == layer, "Navigation closes full view and preserves layer");
        settings.Update(s => s.BeaconRegion = null);
        pump(80);
        Check(!vm.ShowChats && !wall.IsEffectivelyVisible, "Region removal");
        Console.WriteLine($"CartoMini passed {count} checks");
    }
}
