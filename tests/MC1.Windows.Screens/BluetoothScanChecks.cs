using Avalonia.Threading;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

internal static class BluetoothScanChecks
{
    private sealed class Scanner : IBluetoothScanner
    {
        public Action<BleDeviceInfo>? Report { get; private set; }
        public Task Finish { get; set; } = Task.CompletedTask;
        public Task<string?> Availability { get; set; } = Task.FromResult<string?>(null);
        public int Checks { get; private set; }
        public int Starts { get; private set; }
        public Task<string?> CheckAvailabilityAsync() { Checks++; return Availability; }

        public Task ScanAsync(Action<BleDeviceInfo> onFound, CancellationToken ct)
        {
            Starts++;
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
        CheckPromptCancellation(check);
        SavedBluetoothChecks.Run(check);
    }

    internal static void CheckPromptCancellation(Action<bool, string> check)
    {
        static bool Finished(Task task) => SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return task.IsCompletedSuccessfully;
        }, TimeSpan.FromSeconds(2));

        var previous = AppHost.Bluetooth;
        var prompt = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanner = new Scanner { Availability = prompt.Task };
        AppHost.Bluetooth = scanner;
        try
        {
            var first = new ConnectViewModel();
            var stopped = first.ScanCommand.ExecuteAsync(null);
            first.StopScanCommand.Execute(null);
            check(Finished(stopped) && !first.IsScanning && first.ScanCommand.CanExecute(null) && scanner.Starts == 0,
                "Stop releases the scan command while the system prompt is still open");

            var next = new ConnectViewModel();
            var active = next.ScanCommand.ExecuteAsync(null);
            check(scanner.Checks == 1 && next.IsScanning, "Reopening the picker shares the pending permission check");
            prompt.SetResult(null);
            check(Finished(active) && scanner.Starts == 1 && first.BleDevices.Count == 0,
                "A delayed permission grant starts only the current scan");

            var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            scanner.Availability = late.Task;
            var pending = next.ScanCommand.ExecuteAsync(null);
            next.StopScanCommand.Execute(null);
            check(Finished(pending) && scanner.Checks == 2, "A completed permission check is never cached");
            var replacement = new Scanner();
            AppHost.Bluetooth = replacement;
            check(Finished(next.ScanCommand.ExecuteAsync(null)) && replacement.Starts == 1,
                "A different scanner can start while the old prompt is unresolved");
            var status = next.BleStatus;
            late.SetResult("Late refusal");
            check(next.BleStatus == status && scanner.Starts == 1, "A late refusal cannot overwrite the new scan");
        }
        finally { AppHost.Bluetooth = previous; }
    }
}
