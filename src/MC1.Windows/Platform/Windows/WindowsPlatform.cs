using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using Microsoft.Win32;
using Windows.Devices.Geolocation;

namespace MC1.Windows.Platform.Windows;

/// <summary>Windows services scoped to this instance. Leave meshcore://, system toasts
/// and lock-screen integration to the regular installation.</summary>
public static class WindowsPlatform
{
    public static void Initialize(MeshApp core)
    {
        var scanner = new WinBleScanner();
        core.BluetoothTransportFactory = t =>
        {
            var address = WinBleTransport.ParseAddress(t.Address);
            return new WinBleTransport(address, t.DisplayName, () => BluetoothRepair.FixedPinFor(t), core.Log,
                scanner.LastAddressType(address));
        };
        AppHost.Bluetooth = scanner;
        AppHost.GetPcLocation = GetLocationAsync;
        // Only an explicit user action registers XCAN for sign-in.
        AppHost.GetAutoStart = AutoStart.IsEnabled;
        AppHost.SetAutoStart = enabled => AutoStart.Set(enabled, core);
        if (core.Settings.Current.StartWithWindows && AutoStart.IsEnabled())
            AutoStart.RefreshPath(core);
        WavPlayer.Initialize(core.Log);
        Controls.StartupSplash.PlayWav = WavPlayer.Play;
        Controls.StartupSplash.StopWav = WavPlayer.Stop;
        // Make the start-up sound and get it ready to play while the window opens.
        if (core.Settings.Current.StartupAnimation && core.Settings.Current.StartupSound)
            _ = Task.Run(() => WavPlayer.Prepare(Controls.StartupSound.Wav));
        SerialPortNames.Provider = ReadSerialPortNames;
        UnreadBadge.TaskbarOverlay = (window, count) =>
        {
            try { TaskbarOverlay.Set(window, count); }
            catch (Exception ex) { core.Log.Debug("App", "Taskbar badge unavailable: " + ex.Message); }
        };
        AppHost.SystemAnimationsEnabled = ClientAreaAnimationsEnabled;
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Resume) core.ResumeBluetooth(afterSleep: true);
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

    /// <summary>Windows Settings → Accessibility → Visual effects → "Animation effects".</summary>
    private static bool ClientAreaAnimationsEnabled()
    {
        const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        try { return !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, out var on, 0) || on != 0; }
        catch { return true; }
    }

    private static async Task<(double Lat, double Lon)?> GetLocationAsync()
    {
        try
        {
            var access = await Geolocator.RequestAccessAsync();
            if (access != GeolocationAccessStatus.Allowed) return null;
            var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.High };
            var pos = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(20));
            return (pos.Coordinate.Point.Position.Latitude, pos.Coordinate.Point.Position.Longitude);
        }
        catch { return null; }
    }

    /// <summary>Maps "COM5" → "USB Serial Device (COM5)" using the device registry.</summary>
    private static IReadOnlyDictionary<string, string> ReadSerialPortNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bus in new[] { @"SYSTEM\CurrentControlSet\Enum\USB", @"SYSTEM\CurrentControlSet\Enum\FTDIBUS", @"SYSTEM\CurrentControlSet\Enum\BTHENUM" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(bus);
            if (root is null) continue;
            foreach (var devName in root.GetSubKeyNames())
            {
                using var dev = root.OpenSubKey(devName);
                if (dev is null) continue;
                foreach (var instName in dev.GetSubKeyNames())
                {
                    using var inst = dev.OpenSubKey(instName);
                    using var parms = inst?.OpenSubKey("Device Parameters");
                    if (parms?.GetValue("PortName") is string port && port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                    {
                        var friendly = inst!.GetValue("FriendlyName") as string ?? inst.GetValue("DeviceDesc") as string;
                        if (friendly is not null)
                        {
                            var semi = friendly.LastIndexOf(';');
                            if (friendly.StartsWith('@') && semi >= 0) friendly = friendly[(semi + 1)..];
                            map[port] = friendly.Contains(port, StringComparison.OrdinalIgnoreCase) ? friendly : $"{friendly} ({port})";
                        }
                    }
                }
            }
        }
        return map;
    }
}
