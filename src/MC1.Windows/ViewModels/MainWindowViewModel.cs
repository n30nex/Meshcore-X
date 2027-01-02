using Avalonia.Threading;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public enum Page {
 Chats, Contacts, Map, Tools, Radio, Settings, CoreScope, Home }

public sealed partial class NavItem(Page page, string label, string iconKey) : ObservableObject, ISummaryRow
{
    public Page Page { get; } = page;
    public string Label { get; } = label;
    public string IconKey { get; } = iconKey;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleName))] private int _badge;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleName))] private bool _alert;
    public string AccessibleName => Label + (Badge > 0 ? $", {Badge}" : "") + (Alert ? ", alert" : "");
}

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly Debouncer _statusRefresh;
    private readonly DispatcherTimer _healthClock = new() { Interval = TimeSpan.FromSeconds(10) };
    private volatile bool _suspended;
    internal bool HealthClockRunning => _healthClock.IsEnabled;
    internal bool WorkspaceVisible => !_suspended;

    public MainWindowViewModel()
    {
        Carto = new CartoViewModel(this);
        Chats = new ChatsViewModel(this);
        Contacts = new ContactsViewModel(this);
        Map = new MapViewModel(this);
        Tools = new ToolsViewModel(this);
        Radio = new RadioViewModel(this);
        Settings = new SettingsViewModel(this);
        Home = new HomeViewModel(this);
        Search = new WorkspaceSearchViewModel(this);
        NavItems =
        new ObservableCollection<NavItem>([
            new(Page.Home, L.T("Home"), "Icon.HomeOutline"),
            new(Page.Chats, L.T("Chats"), "Icon.ChatOutline"),
            new(Page.Contacts, L.T("Contacts"), "Icon.AccountMultipleOutline"),
            new(Page.Map, L.T("Map"), "Icon.MapOutline"),
            new(Page.Tools, L.T("Tools"), "Icon.ToolboxOutline"),
            new(Page.Radio, L.T("Radio"), "Icon.RadioTower"),
            new(Page.Settings, L.T("Settings"), "Icon.CogOutline"),
        ]);
        _selectedNav = NavItems.First(n => n.Page == Page.Chats);
        _navCollapsed = Core.Settings.Current.NavCollapsed;
        _currentPage = Chats;
        if (Core.Settings.Current.StartOnHome) Navigate(Page.Home);
        else ChatsPage = Chats;
        Track(() => { Home.Deactivate(); Map.OnHidden(); Contacts.HideInspector(); Search.Close(); });
        _statusRefresh = new Debouncer(TimeSpan.FromMilliseconds(80), RefreshStatus);
        void QueueStatus() { if (!_suspended) _statusRefresh.Trigger(); }
        OnStatus(QueueStatus);
        OnData(c => { if (c.Kind is DataKind.Radio or DataKind.Conversations) QueueStatus(); });
        Action settingsChanged = () => Ui(() =>
        {
            Carto.Refresh();
            SyncCoreScope();
            OnPropertyChanged(nameof(RegionLabel));
            RefreshHealth();
            UpdateBatteryText();
        });
        Core.Settings.Changed += settingsChanged;
        Track(() => Core.Settings.Changed -= settingsChanged);
        SyncCoreScope();
        RefreshStatus();
        _healthClock.Tick += (_, _) =>
        {
            RefreshHealth();
            if (Settings.IsNotifications) Settings.RefreshAlertState();
        };
        _healthClock.Start();
        Track(_healthClock.Stop);
    }

    public WorkspaceSearchViewModel Search { get; }
    public CartoViewModel Carto { get; }
    public HomeViewModel Home { get; }
    public ChatsViewModel Chats { get; }
    public ContactsViewModel Contacts { get; }
    public MapViewModel Map { get; }
    public ToolsViewModel Tools { get; }
    public RadioViewModel Radio { get; }
    public SettingsViewModel Settings { get; }
    public string RegionLabel => RegionPickerViewModel.CurrentLabel;
    [RelayCommand] private Task ChangeRegion() => RegionPickerViewModel.ChooseAsync();
    [RelayCommand] private Task BrowseRegion() => BeaconViewModel.BrowseAsync();
    /// <summary>The tab bar's pages; CoreScope is there only while a CoreScope link is saved.</summary>
    public ObservableCollection<NavItem> NavItems { get; }

    /// <summary>The CoreScope tab, while a link is saved (null otherwise).</summary>
    public CoreScopeViewModel? CoreScope { get; private set; }

    /// <summary>The CoreScope page once it has been opened: kept on screen (hidden) so its browser isn't reloaded.</summary>
    [ObservableProperty] private CoreScopeViewModel? _coreScopePage;

    // Retain one thread view. Desktop Home can also prepare the list while idle.
    [ObservableProperty] private ChatsViewModel? _chatsPage;
    public bool IsChatsShown => CurrentPage == Chats;
    public ViewModelBase? PageContent => IsChatsShown || IsCoreScopeShown ? null : CurrentPage;
    public bool IsCoreScopeShown => CurrentPage is CoreScopeViewModel;

    partial void OnCurrentPageChanged(ViewModelBase value)
    {
        if (value == Chats) ChatsPage = Chats;
        OnPropertyChanged(nameof(PageContent));
        OnPropertyChanged(nameof(IsChatsShown));
        OnPropertyChanged(nameof(IsCoreScopeShown));
        if (CoreScope is { } cs) cs.IsShown = value == cs;
    }

    /// <summary>Adds, updates or removes the CoreScope tab to match the saved link.</summary>
    private void SyncCoreScope()
    {
        var s = Core.Settings.Current;
        var item = NavItems.FirstOrDefault(n => n.Page == Page.CoreScope);
        if (s.CoreScopeUrl is not { } url)
        {
            if (item is null) return;
            if (SelectedNav == item) Navigate(Page.Settings);
            NavItems.Remove(item);
            CoreScopePage = null;
            CoreScope = null;
            OnPropertyChanged(nameof(CoreScope));
            return;
        }
        if (CoreScope is null)
        {
            CoreScope = new CoreScopeViewModel(this, url, s.CoreScopeName);
            OnPropertyChanged(nameof(CoreScope));
        }
        else CoreScope.SetLink(url, s.CoreScopeName);
        if (item is null)
        {
            // Next to the map: it's the mesh as the region's observers hear it.
            var at = NavItems.IndexOf(NavItems.First(n => n.Page == Page.Map)) + 1;
            NavItems.Insert(at, new NavItem(Page.CoreScope, CoreScopeLink.DefaultName, "Icon.MonitorDashboard"));
        }
    }

    /// <summary>Settings ▸ General, where the CoreScope link is.</summary>
    public void OpenCoreScopeSettings()
    {
        Navigate(Page.Settings);
        Settings.ShowCategory("general");
    }

    [ObservableProperty] private NavItem _selectedNav;

    /// <summary>The tab bar shows only icons.</summary>
    [ObservableProperty] private bool _navCollapsed;

    partial void OnNavCollapsedChanged(bool value)
    {
        if (Core.Settings.Current.NavCollapsed != value) Core.Settings.Update(s => s.NavCollapsed = value);
    }

    [RelayCommand]
    public void ToggleNav() => NavCollapsed = !NavCollapsed;
    [ObservableProperty] private ViewModelBase _currentPage;

    [ObservableProperty] private string _radioName = L.T("No radio");
    [ObservableProperty] private string _radioTitle = L.T("No radio");
    [ObservableProperty] private string _statusText = L.T("Not connected");
    [ObservableProperty] private string _statusIcon = "Icon.LanDisconnect";
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isSyncing;
    [ObservableProperty] private double _syncProgress;
    [ObservableProperty] private bool _syncIndeterminate;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleConnection))] private string? _batteryText;
    [ObservableProperty] private string _batteryIcon = "Icon.BatteryOutline";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleConnection))] private bool _hasBattery;
    [ObservableProperty] private bool _contactsFull;
    [ObservableProperty] private int _unreadTotal;
    [ObservableProperty] private string _connectButtonText = L.T("Connect");
    [ObservableProperty] private bool _showReconnecting;

    public ObservableCollection<ToastItem> Toasts { get; } = new();

    partial void OnSelectedNavChanged(NavItem value)
    {
        Carto.Dismiss();
        ConnectionOpen = false;
        var fromChat = CurrentPage == Chats;
        if (CurrentPage == Home) Home.Deactivate();
        if (CurrentPage == Map) Map.OnHidden();
        if (CurrentPage == Contacts) Contacts.HideInspector();
        Search.Close();
        CurrentPage = value.Page switch
        {
            Page.Home => Home,
            Page.Chats => Chats,
            Page.Contacts => Contacts,
            Page.Map => Map,
            Page.Tools => Tools,
            Page.Radio => Radio,
            Page.CoreScope when CoreScope is { } cs => cs,
            _ => Settings,
        };
        if (CurrentPage is CoreScopeViewModel shown) CoreScopePage = shown;
        Chats.SetVisible(value.Page == Page.Chats);
        if (value.Page == Page.Home && !_suspended) Home.Activate();
        if (value.Page == Page.Map)
        {
            if (_suspended) Map.ShowReturnToChat = fromChat && Chats.Active != null;
            else Map.OnShown(fromChat);
        }
        if (value.Page == Page.Contacts) Contacts.Reload();
        if (value.Page == Page.Radio) Radio.OnShown();
        if (value.Page == Page.Settings) Settings.OnShown();
        if (value.Page == Page.Tools && Tools.Current is ToolPage tp) tp.OnShown();
    }

    public void Navigate(Page page)
    {
        // A notification can open a different thread while Chats is under Live Carto.
        if (SelectedNav.Page == page) Carto.Dismiss();
        SelectedNav = NavItems.FirstOrDefault(n => n.Page == page) ?? NavItems.First(n => n.Page == Page.Settings);
    }

    partial void OnUnreadTotalChanged(int value) => AppHost.UnreadChanged?.Invoke(value);

    // Keep the radio, message queue and alerts running. Only the visible page
    // needs local history snapshots, region requests or relative-time updates.
    internal void SetMobileForeground(bool active)
    {
        Core.Messages.AppIsForeground = active;
        if (_suspended == !active) return;
        _suspended = !active;
        if (!active)
        {
            Home.RememberAway(flush: true);
            _healthClock.Stop();
            Search.Close();
            if (CurrentPage == Home) Home.Deactivate();
            if (CurrentPage == Map) Map.OnHidden();
            if (CurrentPage == Chats) Chats.Active?.SuspendBeacon();
            return;
        }

        _healthClock.Start();
        Core.ResumeBluetooth();
#if !XCAN_FDROID
        if (OperatingSystem.IsAndroid() && _firstRunStarted && AppHost.Main == this)
            _ = Settings.RefreshReleaseAsync(automatic: true);
#endif
        OnWindowActivated();
        if (CurrentPage == Home) Home.Activate(resuming: true);
        if (CurrentPage == Map) Map.OnShown(Map.ShowReturnToChat);
        if (CurrentPage == Tools && Tools.Current == Tools.RxLog) Tools.RxLog.Resume();
        RefreshStatus();
    }

    /// <summary>Called when the window comes back to the foreground: the chat on screen counts as read.</summary>
    public void OnWindowActivated()
    {
        Home.ReturnedToApp();
        if (SelectedNav.Page == Page.Chats && !Carto.Expanded) Chats.SetVisible(true);
    }

    /// <summary>After the PC is unlocked: if MeshCore's window is the active one, its open chat is read now.</summary>
    public void OnWindowActivatedIfActive()
    {
        if (Core.Messages.AppIsForeground) OnWindowActivated();
    }

    private string? _restoringRadio;
    private void RefreshStatus()
    {
        if (_suspended) return;
        var c = Core;
        MaybeOfferRadioSetup();
        if (c.Status == LinkStatus.Reconnecting) _restoringRadio = c.RadioId;
        if (c.Status is LinkStatus.Disconnected or LinkStatus.Failed) _restoringRadio = null;
        if (c.IsReady && _restoringRadio != null)
        {
            if (_restoringRadio == c.RadioId && c.Messages.AppIsForeground && !c.Messages.ScreenLocked)
                FieldChime.Cue(AlertCue.Restored, c.Settings.Current);
            _restoringRadio = null;
        }
        IsConnected = c.IsConnected;
        RadioTitle = c.SelfInfo?.Name is { Length: > 0 } n ? n : c.Radio?.Name is { Length: > 0 } rn ? rn : L.T("No radio");
        RadioName = c.SelfInfo?.Name is not { Length: > 0 } && c.Radio?.Name is { Length: > 0 }
            ? L.F("{0} (offline)", RadioTitle) : RadioTitle;
        ShowReconnecting = c.Status == LinkStatus.Reconnecting;
        (StatusText, StatusIcon) = c.Status switch
        {
            // Like the iPhone app: "Sync failed" for a while when part of the sync failed (the link still works), then
            // "Ready" briefly once the radio's queued messages are in, then the connection.
            LinkStatus.Ready when RecentFor(c.SyncFailedAt, SyncFailedShown) => (L.T("Sync failed"), "Icon.SyncAlert"),
            LinkStatus.Ready when RecentFor(c.LastSyncAt, ReadyShown) => (L.T("Ready"), "Icon.CheckCircle"),
            LinkStatus.Ready => (c.CurrentTarget?.Describe() ?? L.T("Connected"), c.CurrentTarget?.Kind switch
            {
                ConnectionKind.Bluetooth => "Icon.Bluetooth",
                ConnectionKind.Tcp => "Icon.Wifi",
                ConnectionKind.Serial => "Icon.Usb",
                _ => "Icon.CellphoneLink",
            }),
            LinkStatus.Connecting => (c.StatusDetail is null ? L.T("Connecting…") : L.F("Connecting… {0}", c.StatusDetail), "Icon.Sync"),
            // A short catch-up keeps showing "Syncing…" so "Syncing messages…" doesn't flash.
            LinkStatus.Syncing when c.Sync?.Phase == "Messages" && RecentFor(c.MessageSyncStartedAt, MessageSyncLabelDelay) => (L.T("Syncing…"), "Icon.Sync"),
            LinkStatus.Syncing => (SyncingText(c.Sync?.Phase), "Icon.Sync"),
            LinkStatus.Reconnecting => (c.StatusDetail ?? L.T("Reconnecting…"), "Icon.SyncAlert"),
            LinkStatus.Failed => (L.F("Connection failed: {0}", c.StatusDetail ?? ""), "Icon.AlertCircleOutline"),
            _ => (L.T("Not connected"), "Icon.LanDisconnect"),
        };
        IsBusy = c.Status is LinkStatus.Connecting or LinkStatus.Syncing;
        UpdateSyncProgress(c.Sync);
        ConnectButtonText = c.Status is LinkStatus.Ready or LinkStatus.Syncing or LinkStatus.Connecting or LinkStatus.Reconnecting ? L.T("Disconnect") : L.T("Connect");
        var pct = c.BatteryPercent;
        HasBattery = pct is not null && c.IsConnected;
        Home.SampleBattery(c.IsConnected ? c.RadioId : null, pct);
        if (pct is { } p && c.Battery is { } b)
        {
            UpdateBatteryText();
            BatteryIcon = p switch { >= 88 => "Icon.Battery", >= 63 => "Icon.Battery70", >= 38 => "Icon.Battery50", >= 13 => "Icon.Battery20", _ => "Icon.BatteryAlert" };
        }
        ContactsFull = c.ContactsFull;
        UnreadTotal = c.RadioId is null ? 0 : c.Messages.TotalUnread();
        LiveStatusHub.Publish(new LiveStatus(UnreadTotal, 0, c.IsConnected ? pct : null, c.IsConnected && c.Battery is { } bat ? bat.Level / 1000.0 : null,
            c.SelfInfo?.Name ?? c.Radio?.Name ?? "", c.IsConnected, c.Status switch
            {
                LinkStatus.Ready => L.T("Connected"),
                LinkStatus.Syncing or LinkStatus.Connecting => L.T("Connecting"),
                LinkStatus.Reconnecting => L.T("Reconnecting"),
                _ => L.T("Not connected"),
            }));
        // A backup restored while disconnected: offer to write its radio part now that the radio is here.
        if (c.Status != LinkStatus.Ready) _pendingOffered = false;
        else if (!_pendingOffered && c.PendingConfig.IsFor(c.RadioId))
        {
            _pendingOffered = true;
            Dispatcher.UIThread.Post(() => _ = OfferPendingWriteAsync(), DispatcherPriority.Background);
        }
        NavItems.First(n => n.Page == Page.Chats).Badge = UnreadTotal;
        RefreshHealth();
        NavItems.First(n => n.Page == Page.Radio).Alert = c.Status is LinkStatus.Failed or LinkStatus.Reconnecting || ContactsFull;
    }

    internal void UpdateSyncProgress(SyncProgress? sync)
    {
        // Both progress bars stay in the shell after a sync. Stop their animation when idle.
        IsSyncing = sync is not null;
        SyncIndeterminate = sync is { Total: <= 0 };
        SyncProgress = sync is { Total: > 0 } ? 100.0 * sync.Current / sync.Total : 0;
    }

    private static readonly TimeSpan MessageSyncLabelDelay = TimeSpan.FromMilliseconds(500);

    [ObservableProperty] private string _batteryHint = "";
    [ObservableProperty] private string _syncAge = "";
    [ObservableProperty] private string _syncHint = "";
    [ObservableProperty] private string _beaconHealth = "";
    [ObservableProperty] private string _beaconHint = "";
    [ObservableProperty] private bool _beaconError;
    [ObservableProperty] private bool _canReconnect;
    [ObservableProperty] private string _reconnectHint = "";

    private void UpdateBatteryText()
    {
        if (Core.BatteryPercent is not { } p || Core.Battery is not { } b) return;
        var voltage = $"{b.Level / 1000.0:0.00} V";
        BatteryText = Core.Settings.Current.AdvancedMode ? $"{p}% · {voltage}" : $"{p}%";
        BatteryHint = $"Estimated radio battery · {p}% remaining · measured voltage {voltage}";
    }

    [ObservableProperty] private string _radioState = "";
    private void RefreshHealth()
    {
        var region = BeaconViewModel.CurrentRegion;
        var health = BeaconService.StatusFor(region);
        BeaconError = health?.Available == false;
        RadioState = Core.IsReady
            ? Core.CurrentTarget?.Kind == ConnectionKind.Simulator ? L.T("Demo radio")
                : Core.SyncFailedAt.HasValue ? L.T("Sync failed") : L.T("Listening")
            : Core.Status switch
            {
                LinkStatus.Reconnecting => L.T("Reconnecting…"),
                LinkStatus.Failed => L.T("Connection failed"),
                LinkStatus.Disconnected => L.T("Offline"),
                LinkStatus.Syncing => L.T("Syncing…"),
                _ => L.T("Connecting…")
            };
        BeaconHealth = region.Length == 0 ? L.T("Beacon off") : health is null ? L.F("{0} · idle", region)
            : BeaconError ? L.F("{0} · unavailable", region) : $"{region} · {Formatters.Ago(health.CheckedAt)}";
        BeaconHint = region.Length == 0 ? "Choose a region to enable Beacon."
            : health is null ? $"No Beacon lookups for {region} this session."
            : $"Beacon · {region} · last request {(BeaconError ? "failed" : "succeeded")} {health.CheckedAt.LocalDateTime:g}" +
                (BeaconError && health.LastSuccess is { } ok ? $"\nLast successful response {ok.LocalDateTime:g}" : "");
        var synced = Core.LastSyncRadioId == Core.RadioId ? Core.LastSyncAt : null;
        var failed = Core.SyncFailedAt.HasValue && Core.IsConnected;
        SyncAge = failed ? L.T("Sync failed") : synced is { } at ? L.F("Sync {0}", Formatters.Ago(at)) : L.T("No sync yet");
        SyncHint = failed ? Core.SyncFailure ?? "Radio sync failed"
            : synced is { } time ? $"Last radio sync this session · {time.LocalDateTime:g}" : "No radio sync this session";
        var target = Core.ReconnectTarget;
        CanReconnect = Core.Status is LinkStatus.Disconnected or LinkStatus.Failed && target is not null;
        ReconnectHint = target is null ? "" : $"Reconnect to {target.Describe()}";
        UpdateConnection();
        if (CurrentPage == Contacts) Contacts.UpdateTimes();
    }

    [RelayCommand]
    private async Task Reconnect()
    {
        if (Core.Status is LinkStatus.Disconnected or LinkStatus.Failed && Core.ReconnectTarget is { } target)
            await Guard(() => BluetoothRepair.ConnectAsync(target, expectedRadio:
                target.Kind == ConnectionKind.Simulator ? null : Core.RadioId), L.T("Reconnect"));
    }
    private static readonly TimeSpan ReadyShown = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SyncFailedShown = TimeSpan.FromSeconds(7);

    /// <summary>True while <paramref name="since"/> is less than <paramref name="window"/> ago; the status is refreshed when it ends.</summary>
    private bool RecentFor(DateTimeOffset? since, TimeSpan window)
    {
        if (since is not { } t) return false;
        var left = t + window - DateTimeOffset.Now;
        if (left <= TimeSpan.Zero) return false;
        _ = Task.Delay(left + TimeSpan.FromMilliseconds(30)).ContinueWith(_ => _statusRefresh.Trigger(), TaskScheduler.Default);
        return true;
    }

    /// <summary>"Syncing contacts…": the core's phase names ("Contacts", "Channels", "Messages") stay English data.</summary>
    private static string SyncingText(string? phase) => phase switch
    {
        "Contacts" => L.T("Syncing contacts…"),
        "Channels" => L.T("Syncing channels…"),
        "Messages" => L.T("Syncing messages…"),
        null or "" => L.T("Syncing…"),
        _ => L.F("Syncing {0}…", phase.ToLowerInvariant()),
    };

    private bool _pendingOffered;

    private async Task OfferPendingWriteAsync()
    {
        var c = Core;
        if (c.PendingConfig.Current is not { } p || !c.PendingConfig.IsFor(c.RadioId)) return;
        var ok = await AppHost.Dialogs.Confirm(L.T("Finish restoring your backup?"),
            L.F("These are waiting to be written to {0}: {1}.\n\nWrite them to the radio now? (Not now keeps them for later — Settings ▸ Backup & storage.)", p.RadioName, p.Summary),
            L.T("Write to radio"));
        if (!ok) return;
        ShowToast(L.T("Restoring"), L.T("Writing the backup to the radio…"));
        try
        {
            var result = await c.PendingConfig.ApplyAsync();
            ShowToast(L.T("Backup restored"), result);
        }
        catch (Exception ex) { await AppHost.Dialogs.ShowError(L.T("Couldn't write to the radio"), ex.Message); }
    }

    [RelayCommand]
    private async Task ConnectOrDisconnect()
    {
        if (Core.Status is LinkStatus.Ready or LinkStatus.Syncing or LinkStatus.Connecting)
        {
            await Guard(() => Core.DisconnectAsync(), L.T("Disconnect"));
            return;
        }
        if (Core.Status == LinkStatus.Reconnecting)
        {
            Core.CancelReconnect();
            return;
        }
        await ShowConnectDialog();
    }

    [RelayCommand]
    private async Task OpenTcp()
    {
        var dialog = new ConnectViewModel();
        dialog.SelectTcp();
        await AppHost.Dialogs.ShowDialog(dialog, L.T("Connect to a radio"), 560, 620);
    }

    [RelayCommand]
    public async Task ShowConnectDialog()
    {
        var vm = new ConnectViewModel();
        await AppHost.Dialogs.ShowDialog(vm, L.T("Connect to a radio"), 560, 620);
    }

    [RelayCommand]
    private void OpenRadioPage() => Navigate(Page.Radio);

    // MARK: First run

    // Per launch, not per view-model: the view-models are re-created when the language changes mid-guide.
    private static bool _radioSetupPending;
    private static bool _firstRunStarted;

    /// <summary>
    /// After the start-up animation: the welcome guide the very first time MeshCore runs on this PC, then (while no radio
    /// has ever been connected) the prompt to connect one. The first radio to connect gets "Set up your radio".
    /// </summary>
    public async Task StartFirstRunAsync()
    {
        if (_firstRunStarted || AppHost.ShowOverlay is null) return;
        _firstRunStarted = true;
        var store = Core.Settings;
        // A first connection only needs a region and a radio. The full tour stays in About.
#if !XCAN_FDROID
        if (OperatingSystem.IsAndroid() && AppHost.Main == this) _ = Settings.RefreshReleaseAsync(automatic: true);
#endif
        if (!store.Current.BeaconRegionPrompted && string.IsNullOrEmpty(store.Current.BeaconRegion))
        {
            await RegionPickerViewModel.ChooseAsync(firstRun: true);
        }
        var knowsRadio = Core.Db.GetRadios().Count > 0 || Core.IsConnected;
        _radioSetupPending = !knowsRadio && !store.Current.RadioSetupShown;
        if (!knowsRadio) await ShowConnectDialog();
    }

    internal async Task ShowTourAsync()
    {
        if (AppHost.ShowOverlay is not { } show) return;
        var guide = new WelcomeGuideViewModel(includeConnect: !Core.IsConnected);
        await show(guide, 620);
        if (guide.Result == GuideResult.Connect && !Core.IsConnected) await (AppHost.Main ?? this).ShowConnectDialog();
    }

    /// <summary>The first radio ever connected on this PC: offer to name it and pick its preset (once).</summary>
    private void MaybeOfferRadioSetup()
    {
        if (!_radioSetupPending || Core.Status != LinkStatus.Ready || Core.SelfInfo is null || AppHost.ShowOverlay is not { } show) return;
        _radioSetupPending = false;
        Core.Settings.Update(s => s.RadioSetupShown = true);
        Ui(() => _ = show(new RadioSetupViewModel(), 580));
    }

    public void ShowToast(string title, string body, Action? onClick = null) =>
        ShowToastFor(title, body, onClick, null);

    internal void ShowToastFor(string title, string body, Action? onClick, string? group)
    {
        Ui(() =>
        {
            var previous = group == null ? null : Toasts.FirstOrDefault(i => i.Group == group);
            if (previous != null) RemoveToast(previous);
            var t = new ToastItem(title, body, onClick, previous == null && WorkspaceVisible && Appearance.MotionEnabled)
                { Group = group };
            // A burst of messages after a sync must leave the composer accessible.
            while (Toasts.Count >= 2) RemoveToast(Toasts[0]);
            Toasts.Add(t);
            t.Timer = DispatcherTimer.RunOnce(() => DismissToast(t), TimeSpan.FromSeconds(5));
        });
    }

    internal void DismissToast(ToastItem item, bool activate = false)
    {
        if (item.Closing || !Toasts.Contains(item)) return;
        item.Closing = true;
        item.Timer?.Dispose();
        if (item.Animated && WorkspaceVisible && item.Opacity > 0)
        {
            item.Opacity = 0;
            item.Timer = DispatcherTimer.RunOnce(() => RemoveToast(item), ToastItem.FadeDuration);
        }
        else RemoveToast(item);
        if (activate) item.Activate();
    }

    private void RemoveToast(ToastItem item)
    {
        item.Timer?.Dispose();
        item.Timer = null;
        Toasts.Remove(item);
    }

    /// <summary>Handles a notification activation (toast click / quick reply).</summary>
    public void OpenConversation(string key)
    {
        Ui(() =>
        {
            Chats.OpenByKey(key);
            Navigate(Page.Chats);
            AppHost.ActivateWindow?.Invoke();
        });
    }

    public async Task AutoConnectOnLaunch(Func<MeshApp, string?>? launchChat = null)
    {
        var s = Core.Settings.Current;
        Core.LoadOfflineRadio();
        // OpenByKey already loads the conversation list, including when a saved key no longer exists.
        if (launchChat?.Invoke(Core) is { } target)
            OpenConversation(target);
        else if (s.LastConversation?.Split('|', 2) is [var rid, var key] && rid == Core.RadioId && SelectedNav.Page is Page.Chats or Page.Home)
            Chats.OpenByKey(key);
        else
            Chats.Reload();
        if (s.ConnectOnLaunch && s.LastConnection is { } last)
        {
            try { await Core.ConnectAsync(last); }
            catch (Exception ex)
            {
                Core.Log.Warn("Connection", "Auto-connect failed: " + ex.Message);
                if (s.AutoReconnect && last.Kind != ConnectionKind.Simulator) { /* user can retry from the status bar */ }
            }
        }
    }
}

// Reference identity keeps the lifetime of each repeated notification independent.
public sealed partial class ToastItem(string title, string body, Action? onClick, bool animated) : ObservableObject
{
    internal static readonly TimeSpan FadeDuration = TimeSpan.FromMilliseconds(180);
    internal IDisposable? Timer { get; set; }
    internal string? Group { get; init; }
    internal bool Animated { get; } = animated;
    public string Title { get; } = title;
    public string Body { get; } = body;
    [ObservableProperty] private double _opacity = animated ? 0 : 1;
    [ObservableProperty] private bool _closing;
    internal void Activate() => onClick?.Invoke();
}
