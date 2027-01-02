using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record SerialPortRow(string Port, string Description)
{
    public string Title => Description.Length > 0 ? Description : Port;
}

public sealed partial class BleDeviceRow : ObservableObject
{
    public required string Address { get; init; }
    internal bool Seen { get; set; }
    internal string? SavedProfile { get; set; }
    // A service advertisement may arrive before or after the named scan response.
    // Keep the placeholder on the row so a nameless packet never replaces a real name.
    [ObservableProperty] private string _name = L.T("MeshCore radio");
    [ObservableProperty] private string _signal = "";
    [ObservableProperty] private bool _isPaired;
    public string AddressText => Address.Length == 12 ? string.Join(":", Enumerable.Range(0, 6).Select(i => Address.Substring(i * 2, 2))) : Address;
}

/// <param name="Alternate">The same radio's other saved link (WiFi for Bluetooth and the reverse), when known.</param>
public sealed record RecentConnectionRow(ConnectionTarget Target, ConnectionTarget? Alternate = null)
{
    public bool HasAlternate => Alternate is not null;
    public string AlternateText => Alternate?.Kind == ConnectionKind.Bluetooth ? L.T("Connect over Bluetooth") : L.T("Connect over WiFi");
    public string AlternateIcon => Alternate?.Kind == ConnectionKind.Bluetooth ? "Icon.Bluetooth" : "Icon.Wifi";
    public string AlternateTip => Alternate?.Describe() ?? "";
    // The demo radio's stored display name stays English ("Demo radio"); it's shown in the app's language.
    public string Title => Target.Kind == ConnectionKind.Simulator && Target.DisplayName is null or "Demo radio" ? L.T("Demo radio") : Target.DisplayName ?? Target.Address;
    public string Subtitle => Target.Describe();
    public string IconKey => Target.Kind switch
    {
        ConnectionKind.Bluetooth => "Icon.Bluetooth",
        ConnectionKind.Tcp => "Icon.Wifi",
        ConnectionKind.Serial => "Icon.Usb",
        _ => "Icon.CellphoneLink",
    };
}

public sealed partial class ConnectViewModel : ViewModelBase
{
    [RelayCommand] private Task BrowseBeacon() => BeaconViewModel.BrowseAsync();

    private CancellationTokenSource? _scanCts;
    private Task _scannerIdle = Task.CompletedTask;
    private CancellationTokenSource? _connectCts;

    // The OS can keep a permission prompt open after Stop or after the picker closes.
    // Share only the outstanding check for this adapter, never a previous answer.
    private static readonly ConditionalWeakTable<IBluetoothScanner, Lazy<Task<string?>>> s_availability = new();

    private static async Task<string?> CheckAvailabilityAsync(IBluetoothScanner scanner)
    {
        try { return await scanner.CheckAvailabilityAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return L.F("Scan failed: {0}", ex.Message); }
        finally { s_availability.Remove(scanner); }
    }

    public ConnectViewModel()
    {
        BleDevices.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasBluetoothDevices));
        BluetoothSupported = AppHost.Bluetooth is not null;
        RefreshProfiles();
        foreach (var r in Core.Settings.Current.RecentConnections)
        {
            if (!SerialSupported && r.Kind == ConnectionKind.Serial) continue;
            if (!BluetoothSupported && r.Kind == ConnectionKind.Bluetooth) continue;
            var alternate = Core.AlternateLink(r);
            if (!BluetoothSupported && alternate?.Kind == ConnectionKind.Bluetooth) alternate = null;
            Recent.Add(new RecentConnectionRow(r, alternate));
        }
        HasRecent = Recent.Count > 0;
        BluetoothPin = Core.Settings.Current.BluetoothPin;
        var last = Core.ReconnectTarget ?? Profile?.Links.FirstOrDefault(l => l.Target.Kind == ConnectionKind.Bluetooth)?.Target
            ?? Core.Settings.Current.LastConnection;
        if (last is { Kind: ConnectionKind.Tcp }) { Host = last.Address; Port = last.Port.ToString(); }
        TabIndex = last?.Kind switch
        {
            ConnectionKind.Tcp => 2,
            ConnectionKind.Simulator => 3,
            ConnectionKind.Serial when SerialSupported => 1,
            ConnectionKind.Bluetooth when BluetoothSupported => 0,
            _ => OperatingSystem.IsAndroid() ? (BluetoothSupported ? 0 : 2) : BluetoothSupported && OperatingSystem.IsWindows() ? 0 : 1,
        };
    }

    public bool HasBluetoothDevices => BleDevices.Count != 0;
    public bool SerialSupported => !OperatingSystem.IsAndroid();
    public bool UsesSavedPin => OperatingSystem.IsWindows();
    public string PortPrompt => Ports.Count == 0 ? L.T("No serial ports found") : L.T("Choose a serial port");

    public ObservableCollection<SerialPortRow> Ports { get; } = new();
    public ObservableCollection<BleDeviceRow> BleDevices { get; } = new();
    public ObservableCollection<RecentConnectionRow> Recent { get; } = new();
    public Action? Close { get; set; }

    [ObservableProperty] private int _tabIndex;
    [ObservableProperty] private bool _hasRecent;
    [ObservableProperty] private bool _recentExpanded;
    partial void OnHasRecentChanged(bool value)
    {
        if (!value) RecentExpanded = false;
    }
    [ObservableProperty] private SerialPortRow? _selectedPort;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ConnectBluetoothCommand))]
    private BleDeviceRow? _selectedBle;
    partial void OnSelectedBleChanged(BleDeviceRow? value)
    {
        UseFixedPin = false;
        if (UsesSavedPin) BluetoothPin = Core.Settings.Current.BluetoothPin;
    }
    [ObservableProperty] private string _host = "";
    [ObservableProperty] private string _port = "5000";
    [ObservableProperty] private string _bluetoothPin = "";
    [ObservableProperty] private bool _useFixedPin;
    [ObservableProperty] private bool _bluetoothSupported;
    [ObservableProperty] private bool _isScanning;
    private static string? BluetoothHint => OperatingSystem.IsAndroid() ? null :
        L.T("Use companion BLE firmware. Disconnect other apps and phones before scanning.");
    [ObservableProperty] private string? _bleStatus = BluetoothHint;
    [ObservableProperty] private bool _isConnecting;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private string? _error;

    // A saved endpoint is selectable before scanning. It isn't evidence of a live
    // advertisement or OS pairing. Never choose by display name or recents order.
    private void SelectProfileBluetooth()
    {
        if (!BluetoothSupported) return;
        var old = BleDevices.FirstOrDefault(d => d.SavedProfile != null);
        if (old != null)
        {
            old.SavedProfile = null;
            if (!old.Seen) BleDevices.Remove(old);
        }
        SelectedBle = null;
        if (Profile is not { } profile ||
            profile.Links.FirstOrDefault(l => l.Target.Kind == ConnectionKind.Bluetooth)?.Target is not { } target ||
            !OwnsBluetooth(profile.Id, target)) return;

        var row = FindBluetooth(target.Address);
        if (row == null)
        {
            row = new BleDeviceRow { Address = target.Address, Signal = L.T("Saved"),
                Name = string.IsNullOrWhiteSpace(target.DisplayName) ? profile.Title : target.DisplayName };
            BleDevices.Insert(0, row);
        }
        row.SavedProfile = profile.Id;
        SelectedBle = row;
    }

    private static bool OwnsBluetooth(string id, ConnectionTarget target) =>
        !string.IsNullOrWhiteSpace(target.Address) && Core.RadioIdFor(target) == id &&
        RadioLinkRules.SameEndpoint(Core.RadioLinksFor(id)?.Bluetooth, target) &&
        !Core.Settings.Current.RadioLinks.Any(link => link.Key != id && link.Value.Contains(target));

    private BleDeviceRow? FindBluetooth(string address) =>
        BleDevices.FirstOrDefault(d => string.Equals(d.Address, address, StringComparison.OrdinalIgnoreCase));

    private string? ScanSummary(bool finished)
    {
        var count = BleDevices.Count(d => d.Seen);
        if (count > 0) return L.Plural(count, "Found {0} radio.", "Found {0} radios.");
        return finished ? L.T("No radios found. Check Bluetooth and disconnect other phones or apps using this companion, then scan again.") : BluetoothHint;
    }

    partial void OnTabIndexChanged(int value)
    {
        Error = null;
        ShowPairingHelp = false;
        if (value == 0 && BluetoothSupported && BleDevices.Count == 0 && !IsScanning) _ = Scan();
        if (value != 0) StopScan();
        if (value == 1 && SerialSupported) RefreshPorts();
    }

    [RelayCommand]
    private void RefreshPorts()
    {
        Error = null;
#if !XCAN_ANDROID_SHARED
        var names = SerialPortNames.Get();
        var settings = Core.Settings.Current;
        var selected = SelectedPort?.Port ?? (settings.LastConnection is { Kind: ConnectionKind.Serial } last
            ? last.Address : settings.RecentConnections.FirstOrDefault(r => r.Kind == ConnectionKind.Serial)?.Address);
        Ports.Clear();
        foreach (var p in SerialTransport.AvailablePorts()) Ports.Add(new SerialPortRow(p, names.TryGetValue(p, out var d) ? d : ""));
        OnPropertyChanged(nameof(PortPrompt));
        // A built-in Linux ttyS port shouldn't become the default before the USB radio is plugged in.
        SelectedPort = Ports.FirstOrDefault(p => p.Port == selected)
            ?? Ports.FirstOrDefault(p => p.Description.Contains("USB", StringComparison.OrdinalIgnoreCase) || SerialTransport.IsUsbPort(p.Port))
            ?? (OperatingSystem.IsLinux() ? null : Ports.FirstOrDefault());
#endif
    }

    [RelayCommand]
    private async Task Scan()
    {
        if (IsConnecting) return;
        if (AppHost.Bluetooth is not { } bt) { BleStatus = L.T("Bluetooth isn't supported in this build."); return; }
        StopScan();
        using var scan = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _scanCts = scan;
        IsScanning = true;
        var scanning = OperatingSystem.IsAndroid() ? L.T("Scanning for MeshCore radios…")
            : L.T("Scanning for MeshCore radios… make sure the radio is on and not connected to another app.");
        BleStatus = scanning;
        TaskCompletionSource? finished = null;
        try
        {
            await WaitForScannerAsync(scan.Token);
            var check = s_availability.GetValue(bt, static adapter => new(() => CheckAvailabilityAsync(adapter)));
            var reason = await check.Value.WaitAsync(scan.Token);
            scan.Token.ThrowIfCancellationRequested();
            if (_scanCts != scan || !ReferenceEquals(AppHost.Bluetooth, bt)) return;
            if (reason is not null) { BleStatus = reason; return; }
            finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _scannerIdle = finished.Task;
            await bt.ScanAsync(d => Ui(() =>
            {
                if (scan.IsCancellationRequested || _scanCts != scan) return;
                var row = FindBluetooth(d.Address);
                if (row is null)
                {
                    row = new BleDeviceRow { Address = d.Address };
                    BleDevices.Add(row);
                    SelectedBle ??= row;
                }
                if (!row.Seen) row.Signal = "";
                row.Seen = true;
                if (!string.IsNullOrWhiteSpace(d.Name) && d.Name != "MeshCore") row.Name = d.Name;
                if (d.Rssi is { } rssi) row.Signal = $"{rssi} dBm";
                row.IsPaired |= d.IsPaired;
            }), scan.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (_scanCts == scan) BleStatus = L.F("Scan failed: {0}", ex.Message); }
        finally
        {
            finished?.TrySetResult();
            // The OS may finish cancelling after a new scan has started.
            if (_scanCts == scan)
            {
                _scanCts = null;
                IsScanning = false;
                if (BleStatus == scanning)
                    BleStatus = ScanSummary(true);
            }
        }
    }

    // StopScan requests cancellation. The adapter is free only after the platform
    // watcher or helper has finished its own shutdown.
    internal async Task WaitForScannerAsync(CancellationToken ct)
    {
        try { await _scannerIdle.WaitAsync(TimeSpan.FromSeconds(4), ct); }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(L.T("The Bluetooth scan is still stopping. Wait a moment and try again."));
        }
        ct.ThrowIfCancellationRequested();
    }

    [RelayCommand]
    private void StopScan()
    {
        if (_scanCts == null) return;
        _scanCts?.Cancel();
        _scanCts = null;
        IsScanning = false;
        BleStatus = ScanSummary(false);
    }

    private bool CanConnectBluetooth() => SelectedBle != null;

    [RelayCommand(CanExecute = nameof(CanConnectBluetooth))]
    private Task ConnectBluetooth()
    {
        if (SelectedBle is not { } d || !BleDevices.Contains(d)) { Error = L.T("Pick a radio from the list."); return Task.CompletedTask; }
        var target = new ConnectionTarget(ConnectionKind.Bluetooth, d.Address, string.IsNullOrWhiteSpace(d.Name) ? d.AddressText : d.Name);
        if (d.SavedProfile is { } id && (id != Profile?.Id || !OwnsBluetooth(id, target)))
        {
            SelectedBle = null;
            Error = L.T("This connection is no longer saved for the selected radio.");
            return Task.CompletedTask;
        }
        var fixedPin = UsesSavedPin && UseFixedPin ? BluetoothPin.Trim() : null;
        UseFixedPin = false;
        return Connect(target, d.SavedProfile, fixedPin);
    }

    [RelayCommand]
    private Task ConnectSerial()
    {
        if (SelectedPort is not { } p) { Error = L.T("No serial port selected. Plug the radio in with a data USB cable and press Refresh."); return Task.CompletedTask; }
        return Connect(new ConnectionTarget(ConnectionKind.Serial, p.Port, p.Title));
    }

    [RelayCommand]
    private Task ConnectTcp()
    {
        if (!CompanionAddress.TryParse(Host, Port, out var target, out var error))
        {
            Error = error;
            return Task.CompletedTask;
        }
        Host = target.Address;
        Port = target.Port.ToString();
        return Connect(target, ProfileFor(target));
    }

    public void SelectTcp()
    {
        TabIndex = 2;
        if (Host.Length != 0 || Recent.FirstOrDefault(r => r.Target.Kind == ConnectionKind.Tcp)?.Target is not { } last) return;
        Host = last.Address;
        Port = last.Port.ToString();
    }

    // "Demo radio" is saved with the recent connections, so it stays English here (translated in RecentConnectionRow.Title).
    [RelayCommand]
    private Task ConnectDemo() => Connect(new ConnectionTarget(ConnectionKind.Simulator, "demo", "Demo radio"));

    [RelayCommand]
    private Task ConnectRecent(RecentConnectionRow row) => Connect(row.Target, ProfileFor(row.Target));

    /// <summary>Connects a saved radio through its other link (Bluetooth or WiFi).</summary>
    [RelayCommand]
    private Task ConnectAlternate(RecentConnectionRow row) => row.Alternate is { } alt ? Connect(alt, ProfileFor(alt)) : Task.CompletedTask;

    private string? ProfileFor(ConnectionTarget target) =>
        Profiles.FirstOrDefault(r => r.Links.Any(link => RadioLinkRules.SameEndpoint(link.Target, target)))?.Id;

    // MARK: Pairing keeps failing

    /// <summary>Bluetooth pairing failures per radio address since the app started.</summary>
    private static readonly Dictionary<string, int> s_pairingFailures = new(StringComparer.OrdinalIgnoreCase);
    private const int PairingFailuresBeforeHelp = 2;

    /// <summary>Show help only for repeated authentication failures on this radio.</summary>
    [ObservableProperty] private bool _showPairingHelp;

    private void NotePairingResult(ConnectionTarget target, Exception? error)
    {
        ShowPairingHelp = false;
        if (!OperatingSystem.IsWindows() || target.Kind != ConnectionKind.Bluetooth) return;
        if (error is null) { s_pairingFailures.Remove(target.Address); return; }
        if (error is BluetoothUnavailableException { PairedLinkDropped: true }) { ShowPairingHelp = true; return; }
        if (!IsPairingError(error)) return;
        s_pairingFailures[target.Address] = s_pairingFailures.GetValueOrDefault(target.Address) + 1;
        ShowPairingHelp = s_pairingFailures[target.Address] >= PairingFailuresBeforeHelp;
    }

    private static bool IsPairingError(Exception ex) =>
        ex is BluetoothPairingException or { InnerException: BluetoothPairingException } || ex.Data.Contains(BluetoothErrors.PairingKey);

    [RelayCommand] private void OpenBluetoothSettings() => AppHost.Dialogs.OpenUrl("ms-settings:bluetooth");

    [RelayCommand]
    private void RemoveRecent(RecentConnectionRow row)
    {
        Recent.Remove(row);
        HasRecent = Recent.Count > 0;
        Core.Settings.Update(s => s.RecentConnections.RemoveAll(r => r == row.Target));
    }

    private async Task Connect(ConnectionTarget target, string? expectedRadio = null, string? fixedPin = null)
    {
        if (IsConnecting || EditingProfile) return;
        if (Core.IsReady && RadioLinkRules.SameEndpoint(Core.CurrentTarget, target) &&
            (expectedRadio == null || Core.RadioId == expectedRadio)) { Close?.Invoke(); return; }
        if (Core.IsConnected && !await AppHost.Dialogs.Confirm(L.T("Switch connection?"),
                L.F("Disconnect {0} and connect to {1}?", Core.RadioNickname(Core.RadioId) ?? Core.SelfName, target.Describe()), L.T("Switch"))) return;
        StopScan();
        Error = null;
        ShowPairingHelp = false;
        IsConnecting = true;
        Status = L.F("Connecting to {0}…", target.Describe());
        _connectCts = new CancellationTokenSource();
        var closed = false;
        void OnStatus()
        {
            Ui(() =>
            {
                if (Core.Status == LinkStatus.Syncing) Status = L.T("Connected — syncing contacts and messages…");
                if (!closed && Core.Status is LinkStatus.Syncing or LinkStatus.Ready && Core.CurrentTarget == target)
                {
                    closed = true;
                    Close?.Invoke();
                }
            });
        }
        Core.StatusChanged += OnStatus;
        try
        {
            if (target.Kind == ConnectionKind.Bluetooth) await WaitForScannerAsync(_connectCts.Token);
            if (!await BluetoothRepair.ConnectAsync(target, _connectCts.Token, expectedRadio, fixedPin))
            {
                Error = L.T("Your Windows pairing was kept. Check the radio and try again.");
                return;
            }
            NotePairingResult(target, null);
            if (!closed) { closed = true; Close?.Invoke(); }
        }
        catch (OperationCanceledException) { Status = null; }
        catch (Exception ex)
        {
            NotePairingResult(target, ex);
            if (closed) AppHost.Main?.ShowToast(L.T("Connection problem"), ex.Message);
            else Error = Friendly(target, ex);
        }
        finally
        {
            Core.StatusChanged -= OnStatus;
            IsConnecting = false;
            if (!closed)
            {
                Status = null;
                RefreshProfiles(expectedRadio);
            }
        }
    }

    internal static string Friendly(ConnectionTarget t, Exception ex)
    {
        var msg = ex.Message;
        return t.Kind switch
        {
            ConnectionKind.Serial when !OperatingSystem.IsWindows() && ex.GetBaseException() is UnauthorizedAccessException =>
                OperatingSystem.IsLinux()
                    ? L.F("Can't open {0}. Close other serial apps and check access to the device group (often dialout or uucp). Sign out and back in after changing groups.", t.Address)
                    : L.F("Can't open {0}. Close other serial apps, reconnect the radio and allow the USB accessory if macOS asks.", t.Address),
            ConnectionKind.Serial when !OperatingSystem.IsWindows() && !File.Exists(t.Address) =>
                L.F("Can't find {0}. Reconnect the radio and press Refresh in USB to select its current port.", t.Address),
            ConnectionKind.Serial when msg.Contains("denied", StringComparison.OrdinalIgnoreCase) =>
                L.F("{0} is in use by another program (another MeshCore app, a serial monitor or Arduino IDE). Close it and try again.", t.Address),
            ConnectionKind.Serial when ex is MeshCoreException { Kind: MeshCoreErrorKind.Timeout } =>
                L.T("The radio didn't answer. Make sure it runs MeshCore *companion USB* firmware (not repeater firmware)."),
            ConnectionKind.Tcp when ex.GetBaseException() is System.Net.Sockets.SocketException
                { SocketErrorCode: System.Net.Sockets.SocketError.HostNotFound or System.Net.Sockets.SocketError.NoData } =>
                L.F("Could not find {0}. Check the hostname or use the local IP address.", t.Address),
            ConnectionKind.Tcp when ex.GetBaseException() is System.Net.Sockets.SocketException
                { SocketErrorCode: System.Net.Sockets.SocketError.ConnectionRefused } =>
                L.F("{0}:{1} refused the connection. Check the companion TCP port and close any other client.", CompanionAddress.FormatHost(t.Address), t.Port),
            ConnectionKind.Tcp when ex is MeshCoreException { Kind: MeshCoreErrorKind.Timeout } =>
                L.T("TCP connected but MeshCore did not reply. Check the companion firmware or bridge and close any other client."),
            ConnectionKind.Tcp when ex.GetBaseException() is System.Net.Sockets.SocketException or TimeoutException =>
                L.F("Could not reach {0}:{1}. Check the local network and the companion or TCP bridge address.", CompanionAddress.FormatHost(t.Address), t.Port),
            ConnectionKind.Bluetooth when OperatingSystem.IsWindows() && IsPairingError(ex) =>
                L.F("{0} Use the current PIN on the radio. If Windows does not prompt, pair in Bluetooth settings first.", msg),
            ConnectionKind.Bluetooth when ex is not InvalidOperationException =>
                L.F("{0} Another phone or app may be connected. Disconnect it, keep the radio nearby and try again.", msg),
            _ => msg,
        };
    }

    [RelayCommand]
    private void CancelConnect()
    {
        _connectCts?.Cancel();
        _ = Core.DisconnectAsync();
    }

    [RelayCommand]
    private void Cancel()
    {
        StopScan();
        Close?.Invoke();
    }
}
