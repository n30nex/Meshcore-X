using MC1.Windows.Services;
using MC1.Windows.ViewModels;

internal static class BluetoothScanChecks
{
    private sealed class Scanner : IBluetoothScanner
    {
        public Action<BleDeviceInfo>? Report { get; private set; }
        public Task Finish { get; set; } = Task.CompletedTask;
        public Task<string?> CheckAvailabilityAsync() => Task.FromResult<string?>(null);

        public Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
        {
            Report = onFound;
            onFound(new("AABBCC000001", "MeshCore-Maple", null, true));
            onFound(new("AABBCC000001", "", -71, false));
            onFound(new("AABBCC000001", "MeshCore", -71, false));
            onFound(new("AABBCC000002", "", -62, false));
            return Finish;
        }
    }

    public static void Run(Action<bool, string> check)
    {
        var previous = AppHost.Bluetooth;
        var scanner = new Scanner();
        AppHost.Bluetooth = scanner;
        try
        {
            var model = new ConnectViewModel();
            model.ScanCommand.Execute(null);
            check(model.BleDevices.Count == 2 && model.SelectedBle == model.BleDevices[0] &&
                model.SelectedBle is { Name: "MeshCore-Maple", IsPaired: true, Signal: "-71 dBm" },
                "A nameless service advertisement refreshes signal without replacing the selected paired radio name");
            check(model.BleDevices[1].Name == L.T("MeshCore radio"), "A service-only result has a readable label");
            scanner.Report!(new("AABBCC000001", "MeshCore-Late", -94, false));
            check(model.BleDevices[0].Name == "MeshCore-Maple" && model.BleDevices[0].Signal == "-71 dBm",
                "A late advertisement cannot change the selection after scanning ends");
            model.UseFixedPin = true;
            model.SelectedBle = model.BleDevices[1];
            check(!model.UseFixedPin, "Changing the selected radio clears fixed PIN consent");
            var stopping = new TaskCompletionSource();
            scanner.Finish = stopping.Task;
            model.ScanCommand.Execute(null);
            model.StopScanCommand.Execute(null);
            var idle = model.WaitForScannerAsync(default);
            check(!idle.IsCompleted, "Canceling the scan waits for the platform adapter before opening GATT");
            stopping.TrySetResult();
            check(model.WaitForScannerAsync(default).IsCompletedSuccessfully, "Once the scanner stops, connection can continue immediately");
        }
        finally { AppHost.Bluetooth = previous; }
        SavedBluetoothChecks.Run(check);
    }
}
