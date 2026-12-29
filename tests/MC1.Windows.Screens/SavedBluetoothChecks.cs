using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class SavedBluetoothChecks
{
    private sealed class Scanner : IBluetoothScanner
    {
        public int Scans { get; private set; }
        public Task<string?> CheckAvailabilityAsync() => Task.FromResult<string?>(null);
        public Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
        {
            Scans++;
            onFound(new("AABBCC000002", "Maple", -43, true));
            onFound(new("aabbcc000001", "", -61, false));
            return Task.CompletedTask;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var scanner = new Scanner();
        var previous = AppHost.Bluetooth;
        var settings = AppHost.Core.Settings.Current;
        var originalLinks = settings.RadioLinks;
        var originalLast = settings.LastConnection;
        var saved = new ConnectionTarget(ConnectionKind.Bluetooth, "AABBCC000001", "Maple");
        var other = new ConnectionTarget(ConnectionKind.Bluetooth, "AABBCC000002", "Maple");
        try
        {
            AppHost.Bluetooth = scanner;
            // WorkspaceChecks seeds demo as the active offline radio and empty as a second radio.
            settings.LastConnection = other;
            settings.RadioLinks = new() { ["empty"] = new() { Bluetooth = other } };
            var missing = new ConnectViewModel();
            check(missing.SelectedBle == null && !missing.ConnectBluetoothCommand.CanExecute(null),
                "Never select another profile's last Bluetooth target");

            settings.RadioLinks["demo"] = new() { Bluetooth = saved };
            foreach (UserControl view in new UserControl[] { new ConnectView(), new MC1.Windows.Views.Mobile.Connect() })
            {
                var model = new ConnectViewModel();
                view.DataContext = model;
                var window = new Window { Width = 560, Height = 680, Content = view };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    var radios = view.GetVisualDescendants().OfType<ListBox>().Single(l => l.ItemsSource == model.BleDevices);
                    var connect = view.GetVisualDescendants().OfType<Button>().Single(b => b.Command == model.ConnectBluetoothCommand);
                    check(model.SelectedBle is { Address: "AABBCC000001", Name: "Maple", IsPaired: false } &&
                        radios.SelectedItem == model.SelectedBle && connect.IsEffectivelyEnabled && scanner.Scans == 0,
                        "Saved radio visibly selected and Connect enabled without scanning or assuming pairing");
                }
                finally { window.Close(); }
            }

            var vm = new ConnectViewModel();
            var chosen = vm.SelectedBle;
            vm.ScanCommand.Execute(null);
            check(vm.BleDevices.Count == 2 && vm.SelectedBle == chosen && chosen?.Signal == "-61 dBm",
                "Merge by exact address even when a different same-name radio advertises first");
            vm.SelectedBle = vm.BleDevices[1];
            vm.ScanCommand.Execute(null);
            check(vm.SelectedBle?.Address == other.Address, "Scanning never replaces an explicit choice");
            vm.Profile = vm.Profiles.Single(p => p.Id == "empty");
            vm.Profile = vm.Profiles.Single(p => p.Id == "demo");
            check(vm.SelectedBle == chosen, "Changing profiles selects the corresponding Bluetooth address");
            settings.RadioLinks["empty"].Bluetooth = saved;
            check(new ConnectViewModel().SelectedBle == null, "An ambiguous saved endpoint never chooses a profile");
            settings.RadioLinks.Remove("demo");
            vm.ConnectBluetoothCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            check(vm.SelectedBle == null && vm.Error != null && !vm.IsConnecting, "Stale saved link blocked before dialing");
        }
        finally
        {
            settings.RadioLinks = originalLinks;
            settings.LastConnection = originalLast;
            AppHost.Bluetooth = previous;
        }
    }
}
