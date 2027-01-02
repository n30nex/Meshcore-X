using System.Text.Json;
using System.Text.Json.Serialization;

namespace MC1.Core.Services;

public enum ConnectionKind { Serial, Tcp, Bluetooth, Simulator }
public enum WorkspaceBackdrop { Horizon, Still, Glass, Carto }

/// <summary>Local map preference. Zoom is relative to the region's fit in each mini map.</summary>
public sealed record CartoMiniViewport(double Latitude, double Longitude, double ZoomOffset);

/// <summary>Where to find a radio. <see cref="Address"/> is a COM port, "host:port", a Bluetooth address or "demo".</summary>
public sealed record ConnectionTarget(ConnectionKind Kind, string Address, string? DisplayName = null, int Port = 5000)
{
    /// <summary>What to show for this connection ("USB · COM3"), in the app's language. Not stored anywhere.</summary>
    public string Describe() => Kind switch
    {
        ConnectionKind.Serial => L.F("USB · {0}", Address),
        ConnectionKind.Tcp => L.F("TCP / Wi-Fi · {0}:{1}", CompanionAddress.FormatHost(Address), Port),
        ConnectionKind.Bluetooth => L.F("Bluetooth · {0}", DisplayName ?? Address),
        _ => L.T("Demo radio (simulated)"),
    };
}

/// <summary>User preferences persisted as JSON under the current AppPaths root.</summary>
public sealed class AppSettings
{
    public SmartAlertOptions SmartAlerts { get; set; } = new();
    public int RxRetentionDays { get; set; }
    public const int PhoneChatSize = 13;
    public const int PhoneBubbleSpacing = 4;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PhoneChatDefaultsApplied { get; set; }

    // Upgrade the previous pair of defaults only. If either slider has been
    // customized, keep both choices. Later changes back to 15/10 must stick.
    internal void ApplyPhoneChatDefaults()
    {
        if (PhoneChatDefaultsApplied) return;
        if (ChatFontSize == 15 && BubbleSpacing == 10)
        {
            ChatFontSize = PhoneChatSize;
            BubbleSpacing = PhoneBubbleSpacing;
        }
        PhoneChatDefaultsApplied = true;
    }

    // Beacon filters only. The companion's radio preset and flood scope are independent.
    public string? BeaconRegion { get; set; }
    public bool BeaconRegionPrompted { get; set; }
    public bool CartoHome { get; set; } = true;
    public bool CartoChats { get; set; } = true;
    public int CartoRouteHours { get; set; }
    public Dictionary<string, CartoMiniViewport>? CartoMiniViews { get; set; }
    public Dictionary<string, CartoMiniViewport>? CartoPlaces { get; set; }
    public string[]? CartoFavourites { get; set; }
    public int CartoTrailSeconds { get; set; } = 2;
    public bool CartoNight { get; set; }
    public Dictionary<string, RepeaterWatchPreference>? RepeaterWatches { get; set; }

    // Connection
    public ConnectionTarget? LastConnection { get; set; }
    public List<ConnectionTarget> RecentConnections { get; set; } = [];
    public bool AutoReconnect { get; set; } = true;
    // Let the user decide when to connect their companion.
    public bool ConnectOnLaunch { get; set; }
    public string BluetoothPin { get; set; } = "123456";
    /// <summary>Radio id → its Bluetooth and WiFi links, so either can be used (switch, reconnect). Empty in older settings.</summary>
    public Dictionary<string, SavedRadioLinks> RadioLinks { get; set; } = new();

    // Appearance
    /// <summary>The app's language ("es", "zh-Hans", …); null follows Windows' display language.</summary>
    public string? Language { get; set; }
    public string Theme { get; set; } = "Dark";
    public string PaletteId { get; set; } = "aurora";
    public string? AccentHex { get; set; }
    public string? BubbleHex { get; set; }
    public bool OledBlack { get; set; }
    public int GlassIntensity { get; set; } = 65;
    public int BackgroundBrightness { get; set; } = 80;
    public bool DuotoneIcons { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public bool LowPowerMode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WindowsHardwareAcceleration { get; set; }
    public WorkspaceBackdrop BackgroundStyle { get; set; } = WorkspaceBackdrop.Horizon;
    public bool AndroidHorizonMotion { get; set; }
    public string AccentColor { get; set; } = "#06788B";
    public double FontScale { get; set; } = 1.0;
    public bool CompactChatList { get; set; }
    public bool CompactLayout { get; set; }
    public bool AdvancedMode { get; set; }
    public bool StartOnHome { get; set; } = true;
    public double ChatFontSize { get; set; } = 14;
    public double BubbleSpacing { get; set; } = 6;

    // Chats
    public bool ShowLinkPreviews { get; set; } = true;
    public bool ShowInlineImages { get; set; } = true;
    public bool ShowMapPreviews { get; set; } = true;
    public bool ShowHeardRepeats { get; set; } = true;
    public bool SendOnEnter { get; set; } = !OperatingSystem.IsAndroid();
    public bool UseTwentyFourHourTime { get; set; }
    /// <summary>Direct message attempts on the contact's known path (1–4), see <see cref="DmSendBudget"/>.</summary>
    public int DmDirectAttempts { get; set; } = DmSendBudget.DefaultDirectAttempts;
    /// <summary>Flood attempts after the path is cleared (0 = "Fall back to flood" off, 1–4).</summary>
    public int DmFloodAttempts { get; set; } = DmSendBudget.DefaultFloodAttempts;
    /// <summary>Sign-in, repeater/room commands and contact telemetry: when a direct path gets no reply, clear it and try
    /// once by flood ("Path fallback").</summary>
    public bool RemoteFloodFallback { get; set; } = true;
    /// <summary>Confirm manual repeater commands on this device. Background reads never prompt.</summary>
    public bool ConfirmRepeaterCommands { get; set; } = true;

    // Blocks & filters
    /// <summary>Word or phrase rules that hide incoming messages, and which chats they apply to.</summary>
    public TextRulesPreference TextRules { get; set; } = new();

    // Notifications
    public bool NotificationsEnabled { get; set; } = true;
    public bool NotifyDirectMessages { get; set; } = true;
    public bool NotifyChannelMessages { get; set; } = true;
    public bool NotifyMentionsOnly { get; set; }
    public bool NotifyFavoritesOnly { get; set; }
    public bool MarkPriorityAlerts { get; set; } = true;
    public bool NotifyCoverageChanges { get; set; }
    public bool NotifyWatchReturns { get; set; } = true;
    public string[]? HomeOrder { get; set; }
    public string[]? CollapsedWidgets { get; set; }
    public Dictionary<string, long>? LastForeground { get; set; }
    public bool QuietHoursEnabled { get; set; }
    public TimeSpan QuietHoursStart { get; set; } = TimeSpan.FromHours(22);
    public TimeSpan QuietHoursEnd { get; set; } = TimeSpan.FromHours(7);
    public bool NotifyRoomMessages { get; set; } = true;
    public bool NotifyNewContacts { get; set; } = true;
    public bool NotifySstv { get; set; }
    public bool KeepSstvHistory { get; set; } = true;
    public bool NotifyLowBattery { get; set; } = true;
    public bool NotificationSound { get; set; } = true;
    public bool ImportantChatsOnly { get; set; }
    public bool HideAlertText { get; set; }
    public DateTimeOffset? PauseAlertsUntil { get; set; }
    public bool MentionCue { get; set; }
    public bool DirectCue { get; set; }
    public bool LinkCue { get; set; }
    public bool MinimizeToTray { get; set; }

    // Map
    public string MapLayer { get; set; } = "Standard";
    public double MapLatitude { get; set; } = 39.5;
    public double MapLongitude { get; set; } = -98.35;
    public double MapZoom { get; set; } = 4;
    public bool MapViewportSaved { get; set; }
    public bool MapShowChat { get; set; } = true;
    public bool MapShowRepeaters { get; set; } = true;
    public bool MapShowRooms { get; set; } = true;
    public bool MapShowDiscovered { get; set; } = true;
    /// <summary>The map's advanced filters (last heard, hops).</summary>
    public MC1.Core.Maps.MapAdvancedFilter MapFilter { get; set; } = new();
    /// <summary>An offline map download that hasn't finished (resumed after a restart unless the user paused it).</summary>
    public MC1.Core.Maps.OfflineMapDownloadJob? OfflineMapDownload { get; set; }
    /// <summary>Order of the contacts list.</summary>
    public MC1.Core.Models.NodeSortOrder ContactsSortOrder { get; set; } = MC1.Core.Models.NodeSortOrder.LastHeard;
    public bool UseMetricUnits { get; set; } = true;

    // Location
    public bool ShareLocationFromPc { get; set; }

    // Diagnostics
    public bool RxLogEnabled { get; set; } = true;
    public int RxLogMaxEntries { get; set; } = 3000;
    public bool DebugLogging { get; set; }

    // Line of sight defaults
    public double LosHeightA { get; set; } = 2;
    public double LosHeightB { get; set; } = 10;
    public double LosRefractionK { get; set; } = 1.333;

    // Emoji
    public List<string> RecentEmoji { get; set; } = ["👍", "❤️", "😂", "🎉", "👏", "🔥"];

    // Chat appearance (per-conversation backgrounds and colours)
    public bool ChatThemesEnabled { get; set; } = true;
    /// <summary>Keyed by "radioId|conversationKey"; "*" holds the default applied to every chat without its own.</summary>
    public Dictionary<string, ChatTheme> ChatThemes { get; set; } = new();
    public bool ShowUnreadOnTaskbar { get; set; } = true;

    // Window state
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public double ChatSidebarWidth { get; set; } = 310;
    public double ReceptionPanelWidth { get; set; } = 410;
    public double ContactPanelWidth { get; set; } = 380;
    /// <summary>"radioId|conversationKey" of the chat that was open when the app was last used.</summary>
    public string? LastConversation { get; set; }
    /// <summary>Show the navigation rail as a slim icon strip.</summary>
    public bool NavCollapsed { get; set; }
    public List<string>? PinnedTools { get; set; }
#if !XCAN_FDROID
    public bool CheckForUpdates { get; set; } = true;
    public bool DownloadUpdatesAutomatically { get; set; }
    public DateTimeOffset? LastUpdateCheck { get; set; }
    public string? LatestReleaseTag { get; set; }
#endif

    // Windows start-up
    /// <summary>Start the app when the user signs in to Windows.</summary>
    public bool StartWithWindows { get; set; }
    /// <summary>When started with Windows, stay in the notification area instead of opening the window.</summary>
    public bool StartMinimized { get; set; } = true;

    // Lock screen
    /// <summary>While the PC is locked, show new messages and radio battery as a notification on the lock screen.</summary>
    public bool LockScreenStatus { get; set; } = true;

    /// <summary>
    /// The welcome guide was seen. Null in settings saved by versions before the guide existed — those users have used
    /// the app already, so they don't get it.
    /// </summary>
    public bool? WelcomeGuideShown { get; set; }

    /// <summary>The "Set up your radio" step after the first connection was offered.</summary>
    public bool RadioSetupShown { get; set; }

    /// <summary>Play the start-up animation when MeshCore starts (not when the window is reopened from the tray).</summary>
    public bool StartupAnimation { get; set; } = true;
    /// <summary>Sound effects with the start-up animation.</summary>
    public bool StartupSound { get; set; }

    /// <summary>Radio id → the preset last applied from this app (to tell apart presets with the same settings).</summary>
    public Dictionary<string, string> AppliedRadioPresets { get; set; } = new();

    /// <summary>Where the user is, for radio preset recommendations (ISO country, e.g. "CA"); null uses this PC's country.</summary>
    public string? PresetCountry { get; set; }
    /// <summary>The state or province (ISO 3166-2, e.g. "CA-BC") for preset recommendations; null when not picked.</summary>
    public string? PresetArea { get; set; }

    /// <summary>Radio id → radio settings before repeat mode was switched on ("freqMHz,bwKHz,sf,cr"), restored when it's switched off.</summary>
    public Dictionary<string, string> PreRepeatRadio { get; set; } = new();

    /// <summary>The user's state or region CoreScope (MeshCore network analyzer); shown in its own tab when set.</summary>
    public string? CoreScopeUrl { get; set; }
    /// <summary>The CoreScope site's own name ("Colorado Mesh"), read from the site; null until it's known.</summary>
    public string? CoreScopeName { get; set; }
}

/// <summary>Custom look of one conversation. Colours are "#RRGGBB" / "#AARRGGBB"; null means "use the app theme".</summary>
public sealed class ChatTheme
{
    /// <summary>"None", "Color", "Gradient" or "Image".</summary>
    public string BackgroundKind { get; set; } = "None";
    public string? BackgroundColor { get; set; }
    public string? BackgroundColor2 { get; set; }
    /// <summary>"Vertical", "Horizontal" or "Diagonal".</summary>
    public string GradientDirection { get; set; } = "Vertical";
    /// <summary>File name inside the app's backgrounds folder.</summary>
    public string? ImageFile { get; set; }
    /// <summary>0..0.9 — how much the image is faded towards the app background so text stays readable.</summary>
    public double ImageDim { get; set; } = 0.35;
    public string? IncomingBubble { get; set; }
    public string? IncomingText { get; set; }
    public string? OutgoingBubble { get; set; }
    public string? OutgoingText { get; set; }
    public string? PresetName { get; set; }

    [JsonIgnore]
    public bool IsEmpty => BackgroundKind == "None" && IncomingBubble is null && IncomingText is null && OutgoingBubble is null && OutgoingText is null;

    public ChatTheme Clone() => (ChatTheme)MemberwiseClone();
}

public sealed class SettingsStore
{
    public static JsonSerializerOptions JsonOptions => Options;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly object _lock = new();

    public SettingsStore(string path)
    {
        _path = path;
        IsFirstRun = !File.Exists(path);
        Current = Load();
        // Give new installations the glass theme defaults. Keep saved appearance choices on upgrade.
        if (IsFirstRun)
        {
            Current.AccentColor = "#0561D9";
            Current.ChatFontSize = 15;
            Current.BubbleSpacing = 10;
        }
        if (OperatingSystem.IsAndroid()) Current.ApplyPhoneChatDefaults();
    }

    internal bool IsActiveProfile => _path == AppPaths.Settings;
    public AppSettings Current { get; private set; }

    /// <summary>True the very first time MeshCore runs on this PC (no settings were saved before).</summary>
    public bool IsFirstRun { get; }
    public event Action? Changed;

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? new AppSettings();
        }
        catch { /* corrupt: fall back to defaults */ }
        return new AppSettings();
    }

    // Navigation is frequent and does not change display preferences. Backups
    // read Current through Export(), so the latest selection is visible immediately.
    private bool _conversationPending;

    public bool SetLastConversation(string? value)
    {
        lock (_lock)
        {
            if (Current.LastConversation == value) return false;
            Current.LastConversation = value;
            _conversationPending = true;
            return true;
        }
    }

    // Preserve the last active time without broadcasting a preference change on every app switch.
    public void RememberForeground(string radioId, long when, bool flush)
    {
        lock (_lock)
        {
            (Current.LastForeground ??= [])[radioId] = when;
            _conversationPending = true;
            if (flush) SaveCore(onlyPendingConversation: true);
        }
    }

    public void FlushLastConversation() => SaveCore(onlyPendingConversation: true);

    public void Save()
    {
        SaveCore(onlyPendingConversation: false);
        Changed?.Invoke();
    }

    private void SaveCore(bool onlyPendingConversation)
    {
        lock (_lock)
        {
            // A normal save or import may already have persisted the newest value.
            // Never write a snapshot captured by a previous navigation callback.
            if (onlyPendingConversation && !_conversationPending) return;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                // The settings may include a radio PIN. Create privately, even before the atomic rename.
                tmp = _path + "." + Path.GetRandomFileName();
                options.Mode = FileMode.CreateNew;
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(tmp, options))
                JsonSerializer.Serialize(stream, Current, Options);
            File.Move(tmp, _path, true);
            _conversationPending = false;
        }
    }

    public void Update(Action<AppSettings> change)
    {
        change(Current);
        Save();
    }

    public string Export() => JsonSerializer.Serialize(Current, Options);

    public void Import(string json)
    {
        Current = JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        Save();
    }
}

/// <summary>Standard per-user folders.</summary>
public static class AppPaths
{
    // The public upgrade reuses XCAN. Opt-in test builds have a separate profile and activation pipe.
#if XCAN_PATCH_PREVIEW
    public const string ProfileName = XcanBuild.Profile;
#elif XCAN_UPDATER_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-UpdaterPreview";
#elif XCAN_UI_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-UiPreview8";
#elif XCAN_CARTO_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-165Preview2";
#elif XCAN_16_PREVIEW
    // Preview 3 updates Preview 2 in place. Keep the existing 1.6 data and paired radio selection.
    public const string ProfileName = "MeshCore-XCAN-16Preview2";
#elif XCAN_15_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-15Preview3";
#elif XCAN_MAP_LAB
    public const string ProfileName = "MeshCore-XCAN-MapLab";
#elif XCAN_WORKSPACE_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-WorkspacePreview";
#elif XCAN_PERFORMANCE_PREVIEW
    public const string ProfileName = "MeshCore-XCAN-1111PerformancePreview8";
#else
    public const string ProfileName = "MeshCore-XCAN";
#endif
    // A public binary updated in the isolated Windows folder keeps that folder's profile and instance identity.
    public const string UpdaterExecutable = "MeshCore-XCAN-Updater-Preview-x64.exe";
    public const string UpdaterProfile = "MeshCore-XCAN-UpdaterPreview";
    public static string ActiveProfile { get; } = ProfileForExecutable(ProfileName, OperatingSystem.IsWindows() ? Environment.ProcessPath : null);
    internal static string ProfileForExecutable(string profile, string? path) =>
        profile == "MeshCore-XCAN" && string.Equals(Path.GetFileName(path), UpdaterExecutable, StringComparison.OrdinalIgnoreCase)
            ? UpdaterProfile : profile;

    public static string Root { get; set; } = ProfileDirectory(Environment.SpecialFolder.ApplicationData);
    public static string LocalRoot => ProfileDirectory(Environment.SpecialFolder.LocalApplicationData);

    // A fresh Unix account may not have ~/.config yet. Never put a profile in the working directory.
    private static string ProfileDirectory(Environment.SpecialFolder folder)
    {
        var parent = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(parent)) throw new IOException("Could not locate the user data folder.");
        return Path.Combine(parent, ActiveProfile);
    }

    internal static void EnsureRoot()
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Root);
        else
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(Root, ownerOnly);
            // Never change permissions on a custom folder supplied by a caller.
            if (Root == ProfileDirectory(Environment.SpecialFolder.ApplicationData))
                File.SetUnixFileMode(Root, ownerOnly);
        }
    }

    public static string Database => Path.Combine(Root, "meshcoreone.db");
    public static string Settings => Path.Combine(Root, "settings.json");
    public static string Secrets => Path.Combine(Root, "secrets.bin");
    public static string Logs => Path.Combine(Root, "logs");
    public static string TileCache => Path.Combine(Root, "tiles");
    public static string ImageCache => Path.Combine(Root, "images");
    /// <summary>Chat background images chosen by the user.</summary>
    public static string Backgrounds => Path.Combine(Root, "backgrounds");
}
