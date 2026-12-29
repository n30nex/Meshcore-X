using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;
using MeshCore;

internal static class NetworkExplorerChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        const string radio = "demo";
        var core = AppHost.Core;
        if (core.RadioId != radio || core.IsConnected)
            throw new InvalidOperationException("Requires the offline WorkspaceChecks demo.");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < 2; i++)
        {
            core.Db.SaveRxLog(new()
            {
                RadioId = radio, ReceivedAt = now - 60000 + i * 150, PayloadType = (int)PayloadType.GroupText,
                PacketHash = "AADDCCEE", RouteType = (int)RouteType.Flood, PathLength = 2 - i,
                PathNodes = i == 0 ? [0x42, 0x34] : [0x34], Snr = 4, Rssi = -90
            });
            core.Db.SaveSnapshot(new()
            {
                RadioId = radio, PublicKey = [0x42, ..new byte[31]], CapturedAt = now - 90000 + i * 60000,
                BatteryMv = 3990 - i * 100, Uptime = 600 + i * 60
            });
        }

        var vm = main.Tools.Network;
        void Wait()
        {
            var end = DateTime.UtcNow.AddSeconds(8);
            do pump(35); while (vm.Busy && DateTime.UtcNow < end);
            check(!vm.Busy, "Network history loaded offline");
            pump(100);
        }
        main.Tools.OpenNetwork("Stations");
        Wait();
        var view = window.GetVisualDescendants().OfType<NetworkExplorerView>().Single();
        void Section(string name)
        {
            var tab = view.GetVisualDescendants().OfType<Button>().Single(b => b.CommandParameter as string == name);
            tab.Command!.Execute(tab.CommandParameter);
            pump(100);
            check(tab.Classes.Contains("selected"), name + " tab selected");
        }
        void Layout(bool wide)
        {
            var map = view.FindControl<Border>("MapPanel")!;
            var list = view.FindControl<ListBox>("Entries")!;
            var details = view.FindControl<Grid>("Details")!;
            check(Grid.GetColumn(details) == (wide ? 1 : 0) && map.Bounds.Width > 170 && map.Bounds.Height > 70 &&
                list.Bounds.Height > 44 && list.ItemCount > 0, wide
                    ? "Desktop map and list fit side by side"
                    : "Phone map and list fit vertically");
        }

        check(vm.Stations && vm.Rows.Any(r => r.Title == "Cedar Hill"), "Station directory shows local relays");
        Section("Coverage");
        check(vm.Heat.Count == 2 && vm.ShowMap, "Coverage plots both final-hop stations");
        var (width, minimum) = (window.Width, window.MinWidth);
        try
        {
            window.Width = 1360;
            pump(180);
            Layout(true);
            window.MinWidth = 320;
            window.Width = 360;
            pump(180);
            Layout(false);
        }
        finally
        {
            window.MinWidth = minimum;
            window.Width = width;
            pump(180);
        }
        var control = view.FindControl<MapControl>("Map")!;
        control.SetCurrentValue(MapControl.SelectedMarkerProperty, vm.Markers.Single(m => m.Label == "Pine Ridge"));
        pump(90);
        check(vm.CanGoBack && vm.Heading == "Pine Ridge" && vm.Rows.Any(r => r.Title == "Cedar Hill"),
            "Selecting a marker opens its observed neighbours");
        check(vm.TryBack() && vm.Coverage && !vm.CanGoBack, "Back returns to the coverage map");
        Section("Health");
        check(vm.Rows.Any(r => r.Title == "Cedar Hill" && r.Detail.Contains("-100 mV")),
            "Repeater health shows the timestamped battery change");
        vm.Period = 3;
        Wait();
        check(vm.Rows.All(r => !r.Detail.Contains(" mV")), "Prior period excludes current battery samples");
        vm.Period = 0;
        Wait();
        main.Tools.OpenNetwork("Stations", "42000000");
        pump(80);
        check(vm.Heading == "Cedar Hill" && vm.CanGoBack, "Dashboard can open one station by key");
        Section("Routes");
        vm.OpenCommand.Execute(vm.Rows.First(r => r.Link != null));
        check(vm.Lines.Count == 1 && vm.Rows.Any(r => r.Path != null) && vm.TryBack(),
            "Selecting a common link shows complete routes through that pair");
        var pair = vm.Rows.Single(r => r.Path is { Hops.Count: 2, AlternativeGroups: > 0 });
        vm.OpenCommand.Execute(pair);
        pump(80);
        check(vm.CanGoBack && vm.Lines.Count == 1 && vm.Rows.Any(r => r.Tag.StartsWith("Alt")),
            "Two-hop route opens its recorded link and the matching alternate");
        vm.OpenCommand.Execute(vm.Rows.First(r => r.Tag.StartsWith("Alt")));
        check(vm.Lines.Count == 0 && vm.TryBack() && vm.Lines.Count == 1 && vm.TryBack() && !vm.CanGoBack,
            "Alternate and back preserve route history");
        pump(100);
    }
}
