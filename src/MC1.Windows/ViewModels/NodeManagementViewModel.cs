using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Controls;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record NeighbourRow(string Name, string KeyText, string HeardText, double Snr, string SnrText, string Color);
public sealed record AclRow(string Name, string KeyText, string Permission);

/// <summary>One of a sensor's settings, with the value being edited.</summary>
public sealed partial class SensorSettingRow(SensorSetting setting) : ObservableObject
{
    public SensorSetting Setting { get; private set; } = setting;
    public string Key => Setting.Key;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsChanged))] private string _value = setting.Value;
    public bool IsChanged => Value != Setting.Value;

    internal void Saved(SensorSetting s) { Setting = s; Value = s.Value; OnPropertyChanged(nameof(IsChanged)); }
}

/// <summary>
/// The "Manage node" dialog for a repeater, room server or sensor. The dialog is only a window onto the node's
/// <see cref="RemoteAdminWorkspace"/>: closing it doesn't stop a status, telemetry or neighbours request (or reading
/// the settings), and opening the node again shows what came back.
/// </summary>
public sealed class NodeManagementViewModel : ViewModelBase
{
    public NodeManagementViewModel(ContactRecord contact)
    {
        Admin = RemoteAdminWorkspace.For(contact);
        Admin.Reattach();
    }

    public RemoteAdminWorkspace Admin { get; }

    /// <summary>Closes the dialog (set by the dialog service).</summary>
    public Action? Close
    {
        get => Admin.Close;
        set => Admin.Close = value;
    }

    /// <summary>The dialog closed: the requests keep going, but nobody is watching the periodic refresh any more.</summary>
    public void Detached()
    {
        Admin.ClearSensitiveDrafts();
        Admin.AutoRefresh = false;
        Admin.Close = null;
    }
}

/// <summary>
/// Remote administration of one repeater, room server or sensor, kept per radio and node while the app runs (like the
/// iPhone's RemoteAdminWorkspaces), so jobs keep running when the user leaves the dialog.
/// </summary>
public sealed partial class RemoteAdminWorkspace : ViewModelBase
{
    private static readonly Dictionary<string, RemoteAdminWorkspace> s_workspaces = new();

    /// <summary>The workspace for this node on the connected radio (created on first use).</summary>
    public static RemoteAdminWorkspace For(ContactRecord contact)
    {
        if (Core.RadioId is not { } radioId) return new RemoteAdminWorkspace(contact, null);
        var key = radioId + "|" + Convert.ToHexString(contact.PublicKey);
        lock (s_workspaces)
        {
            if (s_workspaces.TryGetValue(key, out var existing)) return existing;
            var created = new RemoteAdminWorkspace(contact, key);
            s_workspaces[key] = created;
            return created;
        }
    }

    /// <summary>Whether a workspace for this node is kept (for tests and diagnostics).</summary>
    internal static int Count { get { lock (s_workspaces) return s_workspaces.Count; } }

    private ContactRecord _contact;

    private RemoteAdminWorkspace(ContactRecord contact, string? key)
    {
        _contact = contact;
        Title = contact.DisplayName;
        IsRoom = contact.ContactType == ContactType.Room;
        IsRepeater = contact.ContactType == ContactType.Repeater;
        IsSensor = contact.ContactType == ContactType.Sensor;
        TypeText = Formatters.TypeName(contact.ContactType);
        IconKey = Formatters.ContactIcon(contact.ContactType);
        Emoji = Formatters.AvatarEmoji(contact.DisplayName);
        Color = Formatters.ContactColor(contact.ContactType);
        KeyText = Convert.ToHexString(contact.PublicKey);
        LoadNotebook();
        RefreshSession();
        LoadHistory();
        Action<string, bool> onSession = (_, _) => Ui(RefreshSession);
        Core.Remote.SessionStateChanged += onSession;
        OnStatus(() =>
        {
            if (!IsCurrentRadio || !Core.IsConnected) Ui(() =>
            {
                ClearSensitiveDrafts();
                if (IsLoggedIn || IsAdmin) RefreshSession();
            });
        });
        // Rebuilding the UI (a language change) retires the workspaces with the other view-models.
        Track(() =>
        {
            Core.Remote.SessionStateChanged -= onSession;
            _autoCts?.Cancel();
            if (key is not null) lock (s_workspaces) s_workspaces.Remove(key);
        });
    }

    // The workspace survives the dialog. Keep ordinary drafts, never the password fields.
    internal void ClearSensitiveDrafts()
    {
        SetGuestPassword = "";
        if (CommandHistory.Sensitive(CliInput)) CliInput = "";
    }

    /// <summary>The dialog was opened (again): show the node's current name, route, sign-in and history.</summary>
    public void Reattach()
    {
        ClearSensitiveDrafts();
        RefreshSession();
        LoadHistory();
    }

    public string Title { get; }
    public string TypeText { get; }
    public string IconKey { get; }
    public string? Emoji { get; }
    public string Color { get; }
    public string KeyText { get; }
    public bool IsRoom { get; }
    public bool IsRepeater { get; }
    public bool IsSensor { get; }
    public Action? Close { get; set; }

    // Sensor management (MeshCore One 1.7)
    public ObservableCollection<SensorSettingRow> SensorSettings { get; } = new();
    [ObservableProperty] private bool _sensorSettingsLoaded;
    [ObservableProperty] private string? _sensorNote;

    [RelayCommand]
    private async Task LoadSensorSettings()
    {
        if (!IsAdmin) { Message = L.T("Sensor management requires administrator access."); return; }
        await Run(async () =>
        {
            var list = await Core.Remote.SensorSettingsAsync(_contact);
            SensorSettings.Clear();
            foreach (var setting in list) SensorSettings.Add(new SensorSettingRow(setting));
            SensorSettingsLoaded = true;
            SensorNote = list.Count == 0 ? L.T("This sensor exposes no settings.") : null;
        }, L.T("Loading the sensor's settings…"), e => L.F("Couldn't load the sensor's settings: {0}", e));
    }

    [RelayCommand]
    private async Task SaveSensorSetting(SensorSettingRow row)
    {
        if (!IsAdmin) { Message = L.T("Sensor management requires administrator access."); return; }
        var value = row.Value;
        await Run(async () =>
        {
            var saved = await Core.Remote.SetSensorSettingAsync(_contact, row.Setting, value);
            row.Saved(saved);
            Message = L.T("Setting verified.");
        }, L.F("Saving {0}…", row.Key), e => e);
    }

    [RelayCommand]
    private async Task RebootSensor()
    {
        if (!IsAdmin) { Message = L.T("Sensor management requires administrator access."); return; }
        if (!await AppHost.Dialogs.Confirm(L.T("Reboot sensor?"), L.T("Send a reboot request to this sensor?"), L.T("Reboot"), destructive: true)) return;
        await Run(async () =>
        {
            await Core.Remote.RebootSensorAsync(_contact);
            SensorSettingsLoaded = false;
            SensorSettings.Clear();
            Message = L.T("Reboot request sent. The sensor has not confirmed a restart. Authenticate again before sending more commands.");
        }, L.T("Sending reboot request…"), e => L.F("Reboot failed: {0}", e));
    }

    public ObservableCollection<DetailRow> StatusRows { get; } = new();
    public ObservableCollection<DetailRow> PacketRows { get; } = new();
    public ObservableCollection<DetailRow> TelemetryRows { get; } = new();
    public ObservableCollection<NeighbourRow> Neighbours { get; } = new();
    public ObservableCollection<AclRow> Acl { get; } = new();
    public ObservableCollection<ChartSeries> BatterySeries { get; } = new();
    public ObservableCollection<ChartSeries> NoiseSeries { get; } = new();
    public ObservableCollection<ChartSeries> SnrSeries { get; } = new();
    public ObservableCollection<CliLine> CliLines { get; } = new();
    public IReadOnlyList<string> HistoryWindows { get; } = [L.Plural(24, "{0} hour", "{0} hours"), L.Plural(7, "{0} day", "{0} days"), L.Plural(30, "{0} day", "{0} days")];

    [ObservableProperty] private string _sessionText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasAclAccess), nameof(CanRequestAcl))]
    [NotifyCanExecuteChangedFor(nameof(RequestAclCommand))]
    private bool _isLoggedIn;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanEditSettings), nameof(HasAclAccess), nameof(CanRequestAcl))]
    [NotifyCanExecuteChangedFor(nameof(RequestAclCommand))]
    private bool _isAdmin;
    [ObservableProperty] private string _routeText = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanRequestAcl)), NotifyCanExecuteChangedFor(nameof(RequestAclCommand))]
    private bool _busy;
    [ObservableProperty] private string? _message;
    [ObservableProperty] private string? _statusUpdated;
    [ObservableProperty] private string? _ownerInfo;
    [ObservableProperty] private string? _firmware;
    [ObservableProperty] private int _historyWindow;
    [ObservableProperty] private string _historySummary = "";
    [ObservableProperty] private bool _autoRefresh;
    [ObservableProperty] private string _cliInput = "";
    [ObservableProperty] private int _revision;

    // Settings (read via CLI)
    public bool CanEditSettings => IsAdmin && SettingsLoaded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HiddenFromDiscovery), nameof(CanEditSettings))] private bool _settingsLoaded;
    [ObservableProperty] private string? _settingsProgress;
    [ObservableProperty] private string _setName = "";
    [ObservableProperty] private string _setFrequency = "";
    [ObservableProperty] private string _setBandwidth = "";
    [ObservableProperty] private string _setSf = "";
    [ObservableProperty] private string _setCr = "";
    [ObservableProperty] private string _setTx = "";
    [ObservableProperty] private bool _setRepeat;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HiddenFromDiscovery))] private string _setAdvertInterval = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HiddenFromDiscovery))] private string _setFloodAdvertInterval = "";
    [ObservableProperty] private string _setFloodMax = "";
    [ObservableProperty] private string _setLat = "";
    [ObservableProperty] private string _setLon = "";
    [ObservableProperty] private string _setOwnerInfo = "";
    [ObservableProperty] private string _setGuestPassword = "";
    [ObservableProperty] private bool _setAllowReadOnly;
    [ObservableProperty] private string _nodeClock = "";
    [ObservableProperty] private string _nodeVersion = "";

    private CancellationTokenSource? _autoCts;

    /// <summary>A repeater with both advert intervals at 0 doesn't answer Node Discovery (explained under the intervals).</summary>
    public bool HiddenFromDiscovery => IsRepeater && SettingsLoaded && SetAdvertInterval.Trim() == "0" && SetFloodAdvertInterval.Trim() == "0";

    partial void OnHistoryWindowChanged(int value) => LoadHistory();

    partial void OnAutoRefreshChanged(bool value)
    {
        _autoCts?.Cancel();
        _autoCts = null;
        if (!value) return;
        var cts = new CancellationTokenSource();
        _autoCts = cts;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(60), cts.Token); } catch { return; }
                Ui(() => { if (_autoCts == cts && !cts.IsCancellationRequested && !Busy) _ = RequestStatus(); });
            }
        });
    }

    private void RefreshSession()
    {
        if (!IsCurrentRadio)
        {
            IsLoggedIn = IsAdmin = false;
            SessionText = L.T("Open this repeater on its original radio profile.");
            return;
        }
        _contact = Core.Db.GetContactByKey(_contact.RadioId, _contact.PublicKey) ?? _contact;
        var s = Core.IsConnected ? Core.Db.GetRemoteSessionByKey(_contact.RadioId, _contact.PublicKey) : null;
        IsLoggedIn = s is { IsConnected: true };
        IsAdmin = s is { IsConnected: true, IsAdmin: true };
        SessionText = s switch
        {
            { IsConnected: true, IsAdmin: true } => L.F("Signed in as admin · {0}", Formatters.AgoMs(s.LastLogin)),
            { IsConnected: true } => s.PermissionLevel == RoomPermission.ReadWrite
                ? L.F("Signed in as member · {0}", Formatters.AgoMs(s.LastLogin))
                : L.F("Signed in as guest · {0}", Formatters.AgoMs(s.LastLogin)),
            _ => L.T("Guest access depends on this node."),
        };
        RouteText = _contact.IsFloodRouted ? L.T("Flood routed") : _contact.HopCount == 0 ? L.T("Direct neighbour")
            : L.Plural(_contact.HopCount, "{0} hop · {1}", "{0} hops · {1}", Formatters.PathText(_contact.OutPath, _contact.HashSize));
    }

    /// <summary>
    /// Runs a request, showing <paramref name="progress"/> meanwhile; <paramref name="failed"/> turns the error message into the
    /// whole (translated) failure sentence.
    /// </summary>
    private async Task Run(Func<Task> action, string progress, Func<string, string> failed)
    {
        if (!CanSend()) return;
        Busy = true;
        Message = progress;
        try { await action(); if (Message == progress) Message = null; }
        catch (Exception ex) { Message = failed(ex.Message); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task Login()
    {
        if (!CanSend()) return;
        var vm = new LoginViewModel(_contact);
        await AppHost.Dialogs.ShowDialog(vm, vm.Title, 440, 360);
        RefreshSession();
    }

    [RelayCommand]
    private async Task Logout()
    {
        var s = Core.Remote.Sessions().FirstOrDefault(x => x.PublicKey.SequenceEqual(_contact.PublicKey));
        if (s is null) return;
        await Run(() => Core.Remote.LogoutAsync(s), L.T("Signing out…"), e => L.F("Signing out failed: {0}", e));
        RefreshSession();
    }

    [RelayCommand]
    private async Task RequestStatus() => await Run(async () =>
    {
        var s = await Core.Remote.RequestStatusAsync(_contact);
        StatusRows.Clear();
        PacketRows.Clear();
        var pct = OcvPresets.LinearPercent(s.Battery);
        StatusRows.Add(new(L.T("Battery"), $"{s.Battery / 1000.0:0.00} V (~{pct}%)", RadioHints.Battery));
        StatusRows.Add(new(L.T("Uptime"), Formatters.Duration(s.Uptime), "Time since this node last started."));
        StatusRows.Add(new(L.T("Noise floor"), $"{s.NoiseFloor} dBm ({ToolsService.NoiseQuality((short)s.NoiseFloor)})", RadioHints.Noise));
        StatusRows.Add(new(L.T("Last RSSI / SNR"), $"{s.LastRssi} dBm · {s.LastSnr:0.#} dB", RadioHints.Signal));
        PacketRows.Add(new(L.T("Packets received"), L.F("{0:N0} (flood {1:N0} · direct {2:N0})", s.PacketsReceived, s.ReceivedFlood, s.ReceivedDirect), "Packets received by the remote node, split by routing method."));
        PacketRows.Add(new(L.T("Packets sent"), L.F("{0:N0} (flood {1:N0} · direct {2:N0})", s.PacketsSent, s.SentFlood, s.SentDirect), "Packets transmitted by the remote node, split by routing method."));
        PacketRows.Add(new(L.T("Air time TX / RX"), $"{Formatters.Duration(s.Airtime)} · {Formatters.Duration(s.RxAirtime)}", RadioHints.Airtime));
        if (s.Uptime > 0) PacketRows.Add(new(L.T("Duty cycle (TX)"), $"{100.0 * s.Airtime / s.Uptime:0.00}%", "Percentage of uptime spent transmitting packets."));
        PacketRows.Add(new(L.T("TX queue"), s.TxQueueLength.ToString(), "Packets waiting for the node to transmit."));
        PacketRows.Add(new(L.T("Duplicates"), L.F("flood {0:N0} · direct {1:N0}", s.FloodDuplicates, s.DirectDuplicates), "Additional copies of packets the node has already seen, grouped by route type."));
        PacketRows.Add(new(L.T("Queue full events"), s.FullEvents.ToString(), "Times the node ran out of space for pending packets."));
        if (s.ReceiveErrors > 0) PacketRows.Add(new(L.T("Receive errors"), s.ReceiveErrors.ToString("N0"), "Reception failures reported by this node."));
        if (s.RoomServerPostedCount is { } posted) PacketRows.Add(new(L.T("Posts stored / pushed"), $"{posted} / {s.RoomServerPostPushCount}"));
        StatusUpdated = L.F("Updated {0}", DateTime.Now.ToString("T"));
        LoadHistory();
        RefreshSession();
    }, L.T("Requesting status…"), e => L.F("Requesting status failed: {0}", e));

    [RelayCommand]
    private async Task RequestTelemetry() => await Run(async () =>
    {
        var t = await Core.Remote.RequestTelemetryAsync(_contact);
        TelemetryRows.Clear();
        foreach (var p in t.DataPoints) TelemetryRows.Add(new DetailRow(L.F("{0} · ch {1}", TelemetryFormat.Label(p), p.Channel), TelemetryFormat.Value(p, Core.Settings.Current.UseMetricUnits)));
        if (TelemetryRows.Count == 0) Message = L.T("The node returned no telemetry (it may only share telemetry with admins or favourites).");
        LoadHistory();
    }, L.T("Requesting telemetry…"), e => L.F("Requesting telemetry failed: {0}", e));

    [RelayCommand]
    private async Task RequestNeighbours() => await Run(async () =>
    {
        var n = await Core.Remote.RequestNeighboursAsync(_contact);
        Neighbours.Clear();
        var contacts = Core.Contacts.GetAll();
        foreach (var x in n.Neighbours.OrderByDescending(x => x.Snr))
        {
            var c = contacts.FirstOrDefault(c => c.PublicKey.StartsWith(x.PublicKeyPrefix));
            var color = x.Snr >= 5 ? "#22A06B" : x.Snr >= -5 ? "#F59E0B" : "#E5484D";
            Neighbours.Add(new NeighbourRow(c?.DisplayName ?? L.T("Unknown"), Convert.ToHexString(x.PublicKeyPrefix), Formatters.Ago(DateTimeOffset.Now.AddSeconds(-x.SecondsAgo)), x.Snr, $"{x.Snr:0.#} dB", color));
        }
        if (Neighbours.Count == 0) Message = L.F("No neighbours reported (total {0}).", n.TotalCount);
    }, L.T("Requesting neighbours…"), e => L.F("Requesting neighbours failed: {0}", e));

    [RelayCommand]
    private async Task RequestOwnerInfo() => await Run(async () =>
    {
        var o = await Core.Remote.RequestOwnerInfoAsync(_contact);
        Firmware = o.FirmwareVersion;
        OwnerInfo = string.IsNullOrWhiteSpace(o.OwnerInfo) ? L.T("(no owner info set)") : o.OwnerInfo;
    }, L.T("Requesting owner info…"), e => L.F("Requesting owner info failed: {0}", e));

    public bool HasAclAccess => IsLoggedIn && IsAdmin;
    public bool CanRequestAcl => HasAclAccess && !Busy;

    // The workspace outlives the dialog. Never retain one admin's list for a later guest.
    partial void OnIsLoggedInChanged(bool value) { if (!value) Acl.Clear(); }
    partial void OnIsAdminChanged(bool value) { if (!value) Acl.Clear(); }

    [RelayCommand(CanExecute = nameof(CanRequestAcl))]
    private async Task RequestAcl()
    {
        if (Busy) return;
        if (!HasAclAccess) { Message = L.T("Sign in as admin first."); return; }
        await Run(LoadAcl, L.T("Requesting access list…"), e => L.F("Requesting access list failed: {0}", e));
    }

    private async Task LoadAcl()
    {
        // The session can expire before a queued click or while the radio is replying.
        RefreshSession();
        if (!HasAclAccess) return;
        var session = Core.Session;
        var a = await Core.Remote.RequestAclAsync(_contact);
        RefreshSession();
        if (!HasAclAccess || session != Core.Session) return;
        Acl.Clear();
        var contacts = Core.Contacts.GetAll();
        foreach (var e in a.Entries)
        {
            var c = contacts.FirstOrDefault(c => c.PublicKey.StartsWith(e.KeyPrefix));
            var perm = (e.Permissions & 0x03) switch { 3 => L.T("Admin"), 2 => L.T("Read/write"), 1 => L.T("Read only"), _ => L.T("Guest") };
            Acl.Add(new AclRow(c?.DisplayName ?? (Core.SelfInfo?.PublicKey.StartsWith(e.KeyPrefix) == true ? L.T("You") : L.T("Unknown")), Convert.ToHexString(e.KeyPrefix), perm));
        }
        if (Acl.Count == 0) Message = L.T("The access list is empty.");
    }

    private void LoadHistory()
    {
        if (!IsCurrentRadio) return;
        var window = HistoryWindow switch { 1 => TimeSpan.FromDays(7), 2 => TimeSpan.FromDays(30), _ => TimeSpan.FromHours(24) };
        var snaps = Core.Remote.History(_contact, window);
        PastTelemetry = snaps.AsEnumerable().Reverse().Where(s => s.TelemetryJson != null).Take(24)
            .Select(s => (s.CapturedAt, Text: RepeaterCommands.TelemetrySummary(s.TelemetryJson)))
            .Where(t => t.Text != null).Select(t => new DetailRow(
                DateTimeOffset.FromUnixTimeMilliseconds(t.CapturedAt).LocalDateTime.ToString("g"), t.Text!)).ToList();
        // Captures with impossible signal values (garbled replies) stay stored but aren't charted.
        var chartable = RadioHistoryFilter.Chartable(snaps);
        BatterySeries.Clear();
        NoiseSeries.Clear();
        SnrSeries.Clear();
        var battery = chartable.Where(s => s.BatteryMv is > 0).Select(s => new ChartPoint(s.CapturedAt, s.BatteryMv!.Value / 1000.0)).ToList();
        var noise = chartable.Where(s => s.NoiseFloor is not null && s.NoiseFloor != 0).Select(s => new ChartPoint(s.CapturedAt, s.NoiseFloor!.Value)).ToList();
        var rssi = chartable.Where(s => s.LastRssi is not null && s.LastRssi != 0).Select(s => new ChartPoint(s.CapturedAt, s.LastRssi!.Value)).ToList();
        var snr = chartable.Where(s => s.LastSnr is not null).Select(s => new ChartPoint(s.CapturedAt, s.LastSnr!.Value)).ToList();
        if (battery.Count > 0) BatterySeries.Add(new ChartSeries { Name = L.T("Battery"), Color = "#22A06B", Points = battery, Fill = true, ShowDots = battery.Count < 40 });
        if (noise.Count > 0) NoiseSeries.Add(new ChartSeries { Name = L.T("Noise floor"), Color = "#E5484D", Points = noise, ShowDots = noise.Count < 40 });
        if (rssi.Count > 0) NoiseSeries.Add(new ChartSeries { Name = L.T("Last RSSI"), Color = "#2463EB", Points = rssi, ShowDots = rssi.Count < 40 });
        if (snr.Count > 0) SnrSeries.Add(new ChartSeries { Name = L.T("Last SNR"), Color = "#7C3AED", Points = snr, ShowDots = snr.Count < 40 });
        HistorySummary = snaps.Count == 0 ? L.T("No history yet — request status or telemetry to start recording.") : L.Plural(snaps.Count, "{0} snapshot in this window", "{0} snapshots in this window");
        Revision++;
    }

    // ---- settings ----

    [RelayCommand]
    private async Task LoadSettings()
    {
        if (!IsAdmin) { Message = L.T("Sign in as admin to read and change settings."); return; }
        await Run(async () =>
        {
            var queries = IsRoom ? RemoteNodeService.RoomSettingQueries : RemoteNodeService.RepeaterSettingQueries;
            // q is the CLI query sent to the node ("get radio"), shown as is.
            var progress = new Progress<string>(q => SettingsProgress = L.F("Reading {0}…", q));
            var r = await Core.Remote.ReadNodeSettingsAsync(_contact, queries, progress);
            if (!IsCurrentRadio) return;
            if (IsRepeater)
            {
                _reading = RepeaterSnapshot.Capture(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), r);
                UpdateComparison();
            }
            string Raw(string q) => r.TryGetValue(q, out var v) ? v switch
            {
                CliResponse.Name n => n.Value,
                CliResponse.Version ver => ver.Value,
                CliResponse.DeviceTime t => t.Value,
                CliResponse.OwnerInfo o => o.Value,
                CliResponse.Raw raw => raw.Value,
                CliResponse.Error e => "⚠ " + e.Message,
                _ => v.ToString() ?? "",
            } : "";
            var inv = CultureInfo.InvariantCulture;
            NodeVersion = Raw("ver");
            NodeClock = Raw("clock");
            SetName = r.GetValueOrDefault("get name") is CliResponse.Name nm ? nm.Value : Raw("get name");
            if (r.GetValueOrDefault("get radio") is CliResponse.Radio radio)
            {
                SetFrequency = radio.Frequency.ToString("0.###", inv);
                SetBandwidth = radio.Bandwidth.ToString("0.######", inv);
                SetSf = radio.SpreadingFactor.ToString();
                SetCr = radio.CodingRate.ToString();
            }
            else SetFrequency = SetBandwidth = SetSf = SetCr = "";
            SetTx = r.GetValueOrDefault("get tx") is CliResponse.TxPower tx ? tx.Value.ToString() : Raw("get tx");
            SetRepeat = r.GetValueOrDefault("get repeat") is CliResponse.RepeatMode { On: true };
            SetAdvertInterval = r.GetValueOrDefault("get advert.interval") is CliResponse.AdvertInterval ai ? ai.Minutes.ToString() : Raw("get advert.interval");
            SetFloodAdvertInterval = r.GetValueOrDefault("get flood.advert.interval") is CliResponse.FloodAdvertInterval fi ? fi.Hours.ToString() : Raw("get flood.advert.interval");
            SetFloodMax = r.GetValueOrDefault("get flood.max") is CliResponse.FloodMax fm ? fm.Hops.ToString() : Raw("get flood.max");
            SetLat = r.GetValueOrDefault("get lat") is CliResponse.Latitude la ? la.Value.ToString("0.000000", inv) : Raw("get lat");
            SetLon = r.GetValueOrDefault("get lon") is CliResponse.Longitude lo ? lo.Value.ToString("0.000000", inv) : Raw("get lon");
            SetOwnerInfo = Raw("get owner.info");
            if (IsRoom)
            {
                SetAllowReadOnly = Raw("get allow.read.only").Contains("on", StringComparison.OrdinalIgnoreCase);
            }
            SettingsLoaded = true;
            SettingsProgress = null;
        }, L.T("Reading settings…"), e => L.F("Reading settings failed: {0}", e));
    }

    /// <summary>Sends a settings command (English CLI, unchanged); <paramref name="label"/> is the setting's translated name shown in messages.</summary>
    private async Task Apply(string command, string label, string? second = null, bool alreadyConfirmed = false)
    {
        if (!IsAdmin) { Message = L.T("Sign in as admin first."); return; }
        string[] commands = second == null ? [command] : [command, second];
        foreach (var line in commands)
        {
            var parts = line.Split(' ', 3);
            if (line.Any(char.IsControl) || parts is ["set", var field, var value] && !RepeaterCommands.ValidValue(field, value))
            {
                Message = L.F("Check the value for {0}. Use a decimal point for numbers.", label);
                return;
            }
        }
        var prompt = command switch
        {
            "advert.zerohop" => (L.T("Send a local advert?"), L.T("Check the repeater firmware, then announce to direct neighbors only. Requires MeshCore 1.14 or later.")),
            "advert" => (L.T("Send a flood advert?"), L.T("Other repeaters can relay this announcement across the mesh.")),
            "clock sync" => (L.T("Sync node clock?"), L.T("Set the remote clock from this device’s current time.")),
            _ => (L.T("Apply changes?"), label + "\n" + string.Join("\n", commands.Select(ChangeText)))
        };
        if (!alreadyConfirmed && !await ConfirmChange(prompt.Item1, prompt.Item2, WarningFor(command))) return;
        if (!IsAdmin) { Message = L.T("Sign in as admin first."); return; }
        var session = Core.Session;
        var acknowledged = 0;
        await Run(async () =>
        {
            foreach (var line in commands)
            {
                // Older firmware matches the "advert" prefix and would flood even an explicit
                // zero-hop request. Check this target after confirmation on the same connection.
                if (line == "advert.zerohop")
                {
                    Message = L.T("Checking local advert support…");
                    var version = await Core.Remote.SendCliAsync(_contact, "ver");
                    if (!SupportsLocalAdvert(version))
                    {
                        Message = L.T("Advert skipped. Couldn’t verify MeshCore 1.14 or later.");
                        return;
                    }
                    Message = L.T("Sending local advert…");
                }
                if (!IsAdmin || Core.Session != session || !CanTarget())
                {
                    Message = L.T("Session changed. Reload settings to verify the node.");
                    return;
                }
                var reply = await Core.Remote.SendCliAsync(_contact, line);
                if (RemoteCliNoReply.ForNode(line) != null) { Message = reply; return; }
                if (line is "clock sync" or "advert" or "advert.zerohop")
                {
                    Message = QuickActionResult(line, reply);
                    if (line == "clock sync" && CliResponse.Parse(reply) is CliResponse.Ok)
                        NodeClock = CliResponse.ParseClock(reply)?.ToString("u") ?? "";
                    return;
                }
                if (CliResponse.Parse(reply) is not CliResponse.Ok &&
                    !(line.StartsWith("password ") && reply.Trim().StartsWith("password now:", StringComparison.OrdinalIgnoreCase)))
                {
                    Message = L.F("{0} not confirmed. Reload settings to check the result.", label);
                    return;
                }
                acknowledged++;
            }
            Message = L.F("{0} acknowledged. Reload settings to verify changes.", label);
        }, L.F("Applying {0}…", label), e => acknowledged > 0
            ? L.T("Only part of the change was confirmed. Reload settings before retrying.")
            : L.F("Applying {0} failed: {1}", label, CommandHistory.Transcript(command, e)));
    }

    [RelayCommand] private Task ApplyName() => Apply($"set name {SetName.Trim()}", L.T("Name"));
    [RelayCommand] private Task ApplyTx() => Apply($"set tx {SetTx.Trim()}", L.T("TX power"));
    [RelayCommand] private Task ApplyRepeat() => Apply($"set repeat {(SetRepeat ? "on" : "off")}", L.T("Repeat mode"));
    [RelayCommand] private Task ApplyAdvertInterval() => Apply($"set advert.interval {SetAdvertInterval.Trim()}", L.T("Advert interval"));
    [RelayCommand] private Task ApplyFloodAdvertInterval() => Apply($"set flood.advert.interval {SetFloodAdvertInterval.Trim()}", L.T("Flood advert interval"));
    [RelayCommand] private Task ApplyFloodMax() => Apply($"set flood.max {SetFloodMax.Trim()}", L.T("Max flood hops"));
    [RelayCommand] private Task ApplyOwnerInfo() => Apply($"set owner.info {SetOwnerInfo.Trim().ReplaceLineEndings("|")}", L.T("Owner info"));
    [RelayCommand]
    private Task ApplyGuestPassword()
    {
        var password = SetGuestPassword.Trim();
        SetGuestPassword = "";
        if (password.Length == 0) return Task.CompletedTask;
        return Apply($"set guest.password {password}", L.T("Guest password"));
    }

    [RelayCommand] private Task ApplyAllowReadOnly() => Apply($"set allow.read.only {(SetAllowReadOnly ? "on" : "off")}", L.T("Read-only access"));

    [RelayCommand]
    private async Task ApplyLocation()
    {
        await Apply($"set lat {SetLat.Trim()}", L.T("Location"), $"set lon {SetLon.Trim()}");
    }

    [RelayCommand]
    private async Task ApplyRadio()
    {
        await Apply($"set radio {SetFrequency.Trim()},{SetBandwidth.Trim()},{SetSf.Trim()},{SetCr.Trim()}", L.T("Radio"));
    }

    [RelayCommand]
    private async Task UseMyRadioSettings()
    {
        if (Core.SelfInfo is not { } s) return;
        var inv = CultureInfo.InvariantCulture;
        SetFrequency = s.RadioFrequency.ToString("0.###", inv);
        SetBandwidth = s.RadioBandwidth.ToString("0.######", inv);
        SetSf = s.RadioSpreadingFactor.ToString();
        SetCr = s.RadioCodingRate.ToString();
        await Task.CompletedTask;
    }

    [RelayCommand]
    private async Task ChangePassword()
    {
        var pwd = await AppHost.Dialogs.Prompt(L.T("Change admin password"), L.T("New admin password for this node:"), "", password: true);
        if (string.IsNullOrEmpty(pwd)) return;
        await Apply($"password {pwd}", L.T("Admin password"));
    }

    [RelayCommand]
    private async Task ReadClock()
    {
        if (!IsRepeater || !IsAdmin) { Message = L.T("Sign in as admin first."); return; }
        await Run(async () =>
        {
            NodeClock = "";
            var reply = await Core.Remote.SendCliAsync(_contact, "clock");
            if (!IsCurrentRadio || !IsAdmin) return;
            if (CliResponse.Parse(reply, "clock") is CliResponse.DeviceTime time)
                NodeClock = time.Value;
            else Message = L.T("This node didn’t return a clock reading.");
        }, L.T("Reading clock…"), e => L.F("Clock request failed: {0}", e));
    }

    internal static bool SupportsLocalAdvert(string reply)
    {
        if (CliResponse.Parse(reply, "ver") is not CliResponse.Version firmware) return false;
        var value = firmware.Value;
        const string prefix = "MeshCore ";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) value = value[prefix.Length..];
        var number = value.Split(' ', 2)[0].TrimStart('v', 'V');
        return Version.TryParse(number, out var version) && version.Build >= 0 && version >= new Version(1, 14, 0);
    }

    // A generic OK for an advert is not evidence that the radio honoured a zero-hop request.
    internal static string QuickActionResult(string command, string reply)
    {
        if (command == "clock sync" && reply.Contains("cannot go backwards", StringComparison.OrdinalIgnoreCase))
            return L.T("The node refused to move its clock backwards.");
        if (CliResponse.Parse(reply) is not CliResponse.Ok)
            return L.T("Command not confirmed. Check access and firmware support.");
        return command switch
        {
            "clock sync" => L.T("Clock sync acknowledged."),
            "advert.zerohop" when reply.Contains("zerohop", StringComparison.OrdinalIgnoreCase) => L.T("Local advert acknowledged."),
            "advert.zerohop" => L.T("Advert acknowledged. The node did not confirm local delivery only."),
            _ => L.T("Flood advert acknowledged.")
        };
    }

    [RelayCommand] private Task SyncClock() => Apply("clock sync", L.T("Clock"));
    [RelayCommand] private Task LocalAdvert() => IsRepeater ? Apply("advert.zerohop", L.T("Local advert")) : Task.CompletedTask;
    [RelayCommand] private Task SendAdvert() => Apply("advert", L.T("Flood advert"));

    [RelayCommand]
    private async Task Reboot()
    {
        if (!await ConfirmChange(L.F("Reboot {0}?", _contact.DisplayName), L.T("The node will be offline for a few seconds."))) return;
        await Apply("reboot", L.T("Reboot"), alreadyConfirmed: true);
    }

    // ---- inline CLI ----

    private readonly CommandHistory _history = new();

    partial void OnCliInputChanged(string value)
    {
        _history.Edited(value);
        UpdateChoices();
    }

    internal InputEntry? Recall(bool older, int caret)
    {
        _history.Select(Core.RadioId, _contact.PublicKey);
        var entry = _history.Move(older, CliInput, caret);
        if (entry is { } line) CliInput = line.Text;
        return entry;
    }

    [RelayCommand]
    private async Task SendCli()
    {
        var cmd = CliInput.Trim();
        // Clear before validation or a confirmation await, including decline and disconnect.
        if (CommandHistory.Sensitive(cmd)) CliInput = "";
        if (cmd.Length == 0 || !CanSend()) return;
        if (cmd.Any(char.IsControl)) { Message = L.T("Enter one command at a time."); return; }
        if (IsRepeater && !RepeaterCommands.IsQuery(cmd) &&
            !await ConfirmChange(L.T("Send repeater command?"), ChangeText(cmd), WarningFor(cmd))) return;
        _history.Select(Core.RadioId, _contact.PublicKey);
        CliLines.Add(new CliLine("> " + _history.Record(cmd), CliLineKind.Input));
        CliInput = "";
        Busy = true;
        try
        {
            var reply = await Core.Remote.SendCliAsync(_contact, cmd, TimeSpan.FromSeconds(12));
            foreach (var l in CommandHistory.Transcript(cmd, reply).Replace("\r", "").Split('\n')) CliLines.Add(new CliLine(l, CliLineKind.Output));
        }
        catch (Exception ex) { CliLines.Add(new CliLine(CommandHistory.Transcript(cmd, ex.Message), CliLineKind.Error)); }
        finally
        {
            Busy = false;
            while (CliLines.Count > 1000) CliLines.RemoveAt(0);
        }
    }

    [RelayCommand]
    private void OpenFullCli()
    {
        Close?.Invoke();
        if (AppHost.Main is not { } main) return;
        main.Navigate(Page.Tools);
        main.Tools.OpenCliFor(_contact);
    }

    [RelayCommand]
    private Task ExportHistory() => SaveDocument(L.T("Export history"), $"{_contact.DisplayName}-history.csv", "csv", L.T("CSV file"), async path =>
    {
        var (csv, count) = await Task.Run(HistoryCsv);
        await AppHost.Dialogs.WriteText(path, csv);
        Message = L.Plural(count, "Exported {0} snapshot.", "Exported {0} snapshots.");
    });

    private (string Csv, int Count) HistoryCsv()
    {
        var snaps = Core.Remote.History(_contact, TimeSpan.FromDays(3650));
        var lines = new List<string> { "time,battery_mv,noise_floor,last_rssi,last_snr,uptime,rx,tx,airtime,telemetry" };
        lines.AddRange(snaps.Select(s => string.Join(',',
            DateTimeOffset.FromUnixTimeMilliseconds(s.CapturedAt).ToString("o"), s.BatteryMv, s.NoiseFloor, s.LastRssi,
            s.LastSnr?.ToString(CultureInfo.InvariantCulture), s.Uptime, s.PacketsReceived, s.PacketsSent, s.Airtime,
            s.TelemetryJson is null ? "" : "\"" + s.TelemetryJson.Replace("\"", "\"\"") + "\"")));
        return (string.Join(Environment.NewLine, lines) + Environment.NewLine, snaps.Count);
    }
}
