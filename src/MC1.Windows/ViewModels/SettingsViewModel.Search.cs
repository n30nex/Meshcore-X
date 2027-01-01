using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed record SettingTarget(string Id, string Title, string CategoryId, string Category, string Keywords);

public sealed partial class SettingsViewModel
{
    // Shared by Settings and the command palette. Id maps to Setting_<id> in SettingsView.
    public IReadOnlyList<SettingTarget> SearchTargets { get; }
    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private string? _requestedSettingId;
    [ObservableProperty] private IReadOnlyList<SettingTarget> _searchResults = [];
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearching));
        var query = value?.Trim() ?? "";
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        SearchResults = terms.Length == 0 ? [] : SearchTargets
            .Where(t =>
            {
                var text = $"{t.Title} {t.Category} {t.Keywords}";
                return terms.All(term => text.Contains(term, StringComparison.CurrentCultureIgnoreCase));
            })
            .OrderByDescending(t => t.Title.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
            .ThenByDescending(t => t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
    }

    [RelayCommand]
    public void ShowSetting(string id)
    {
        if (SearchTargets.FirstOrDefault(t => t.Id == id) is not { } target) return;
        ShowCategory(target.CategoryId);
        if (target.Id == "Palette") ShowAllPalettes = true;
        RequestedSettingId = target.Id;
    }

    [RelayCommand] private void ClearSearch() => SearchQuery = "";

    private IReadOnlyList<SettingTarget> BuildSearchTargets()
    {
        var targets = new List<SettingTarget>();
        var categories = Categories.ToDictionary(c => c.Id, c => c.Name);
        void Add(string category, string id, string title, string keywords) =>
            targets.Add(new(id, L.T(title), category, categories[category], $"{title} {keywords}"));

        Add("general", "BeaconRegion", "Beacon region", "IATA Canada receiver paths repeaters public hashtag location live.meshcore.ca");
        Add("general", "RepeaterCommandMode", "Repeater commands", "confirm command sends no confirmation CLI manage reboot reset répéteur confirmation commandes");
        Add("general", "Language", "Language", "translation windows language");
        Add("general", "UseTwentyFourHourTime", "24-hour clock", "time format 12 24 am pm");
        Add("general", "UseMetricUnits", "Metric units", "distance miles kilometres temperature telemetry");
        Add("general", "StartOnHome", "Open Home on startup", "start dashboard chats launch");
        if (CanAutoStart) Add("general", "StartWithWindows", "Start with Windows", "startup sign in");
        if (CanAutoStart) Add("general", "StartMinimized", "Start in the notification area", "startup minimized tray");
        Add("general", "ConnectOnLaunch", "Connect to the last radio on start", "startup auto connect launch");
        Add("appearance", "StartupAnimation", "Start-up animation", "startup splash launch replay maple leaf");
        if (HasWindowsIntegration) Add("appearance", "StartupSound", "Start-up sound", "startup audio sound effects");
        Add("general", "AutoReconnect", "Reconnect automatically", "connection wireless link bluetooth wifi USB");
        if (HasWindowsIntegration) Add("general", "MinimizeToTray", "Keep running in the tray when closed", "background minimize close");
        if (HasWindowsIntegration) Add("general", "BluetoothPin", "Bluetooth PIN", "pairing code radio connection");
        Add("general", "CoreScope", "CoreScope", "network analyzer URL");

        Add("workspace", "AdvancedMode", "Advanced mode", "simple mode details telemetry radio controls");
        Add("workspace", "PinnedTools", "Pin tools", "navigation shortcuts dock more");
#if XCAN_FDROID
        Add("about", "Updates", "Updates", "F-Droid updates");
#else
        Add("about", "Updates", "Updates", "GitHub automatic release notes update download install restart");
#endif
        Add("appearance", "CompactLayout", "Compact layout", "density compact comfortable spacing chat list");
        Add("workspace", "CompactSidebar", "Compact tab bar", "bottom navigation dock slim sidebar icons labels Ctrl+B");
        Add("workspace", "ResetPaneWidths", "Reset panel widths", "chat contacts reception sidebar size layout splitter");
        Add("appearance", "Palette", "Colour theme", "palette swatches color beacon canadaverse " +
            string.Join(" ", PaletteOptions.Select(p => p.Name)));
        Add("appearance", "Theme", "Light and dark mode", "system auto day night schedule theme");
        Add("appearance", "OledBlack", "OLED black", "amoled true black dark background");
        Add("appearance", "GlassIntensity", "Glass intensity", "opacity transparency");
        Add("appearance", "BackgroundBrightness", "Background brightness", "dim wallpaper");
        Add("appearance", "DuotoneIcons", "Icon style", "outline duotone icons");
        Add("appearance", "ReduceMotion", "Reduce motion", "animations pulse less");
        Add("appearance", "LowPowerMode", "Low power mode", "battery saver energy performance");
        if (HasWindowsIntegration)
            Add("appearance", "WindowsHardwareAcceleration", "Hardware acceleration", "graphics gpu memory ram performance renderer");
        Add("appearance", "BubbleColour", "Outgoing bubble colour", "color messages chat sent default");
        Add("appearance", "BackgroundStyle", "Background", "appearance animated background animation Canadaverse still horizon glass waves wallpaper reduced motion");
        if (HasCarto)
        {
            Add("workspace", "CartoHome", "CartoMini on Home", "Local activity Beacon CartoLite live map packets routes");
            Add("workspace", "CartoChats", "CartoMini in Chats", "sidebar map CartoLite live packets");
        }
        Add("appearance", "Accent", "Accent colour", "color buttons highlight custom hex");
        Add("appearance", "InterfaceScale", "Interface size", "appearance zoom display scale text font larger smaller accessibility UI");
        Add("appearance", "ChatFontSize", "Chat text size", "messages font readability larger");
        Add("appearance", "BubbleSpacing", "Bubble spacing", "chat message gaps density");

        Add("chats", "SendOnEnter", "Enter sends", "send keyboard ctrl enter");
        Add("chats", "ShowLinkPreviews", "Link previews", "URL websites");
        Add("chats", "ShowInlineImages", "Pictures in chats", "images photos inline");
        Add("chats", "ShowMapPreviews", "Map previews", "locations coordinates mini map");
        Add("chats", "ShowHeardRepeats", "Heard repeats", "retransmission channel messages");
        Add("chats", "Delivery", "Delivery (advanced)", "attempts path fallback flood sign-in remote commands telemetry direct message retries");

        Add("filters", "Filters", "Blocks & filters", "rules words phrases hide muted blocked contacts senders");

        Add("looks", "ChatThemesEnabled", "Use custom looks", "appearance themes wallpaper chat");
        Add("looks", "DefaultAppearance", "Default look", "appearance background chat colours colors wallpaper");
        Add("looks", "ChatToCustomize", "Customise a chat", "appearance background customize colours colors wallpaper");
        Add("looks", "ResetChatLooks", "Reset all chat looks…", "restore appearance themes");

        Add("notifications", "NotificationsEnabled", NotificationsLabel, "alerts banners");
        Add("notifications", "PauseAlerts", "Pause 1 hour", "snooze mute alerts resume");
        Add("notifications", "ImportantChatsOnly", "Important chats only", "direct messages mentions");
        Add("notifications", "HideAlertText", "Hide message text", "privacy preview notification");
        Add("notifications", "NotificationSound", "Notification sounds", "mention direct message link restored chime preview");
        if (!IsDesktop) Add("notifications", "AndroidNotifications", "Android notifications", "permission sound vibration lock screen background");
        if (HasWindowsIntegration) Add("notifications", "ShowUnreadOnTaskbar", "Unread badge", "taskbar tray icons");
        Add("notifications", "QuietHours", "Quiet hours", "do not disturb dnd schedule silence snooze start end pause night");
        Add("notifications", "NotifyDirectMessages", "Direct messages", "private alerts DM");
        Add("notifications", "MarkPriorityAlerts", "Highlight important messages", "mentions favourites star priority smart notifications");
        Add("notifications", "NotifyCoverageChanges", "Coverage changes", "signal SNR");
        Add("notifications", "NotifyWatchReturns", "Repeater watch alerts", "repeaters heard again");
        Add("notifications", "NotifyFavoritesOnly", "Direct messages from favourites only", "favorite stations starred contacts");
        Add("notifications", "NotifyChannelMessages", "Channel messages", "public hashtag alerts");
        Add("notifications", "NotifyMentionsOnly", "Channel mentions only", "@mentions mentions me");
        Add("notifications", "SmartAlerts", "Network alerts", "returning repeaters watched stations unusual signal changes");
        Add("notifications", "ChannelRules", "Per-channel alerts", "notification rules channels public hashtag mute muted mentions");
        Add("notifications", "NotifyRoomMessages", "Room posts", "rooms server");
        Add("notifications", "NotifyNewContacts", "New nodes", "discovery contacts");
        Add("notifications", "NotifyLowBattery", "Low radio battery", "power warning");
        Add("notifications", "TestNotification", "Send a test notification", "preview");
        if (HasWidget) Add("notifications", "LockScreenStatus", "Status on the lock screen", "widget install privacy");

        Add("data", "ProfileTransfer", "Move a profile", "encrypted transfer bookmarks passphrase import export");
        Add("diagnostics", "Retention", "RX age limit", "storage keep days cleanup retention history");
        Add("diagnostics", "QuickCheck", "Check database", "integrity maintenance storage health");
        Add("diagnostics", "Health", "Save diagnostic summary", "support private performance memory");
        Add("data", "Backup", "Backup", "back up import restore messages channels contacts paths");
        Add("data", "ExportSettings", "Export app settings", "JSON");
        Add("data", "MapTiles", "Map tiles", "clear offline cache maps");
        Add("data", "LinkPreviewImages", "Link preview images", "clear cache storage");
        Add("data", "DataFolder", "Data folder", "Open files profile database location");

        Add("diagnostics", "RxLogEnabled", "Record RX log", "receive packets captures logging");
        Add("diagnostics", "RxLogMaxEntries", "RX log size", "limit entries keep");
        Add("diagnostics", "DebugLogging", "Verbose logging", "debug frames");
        Add("diagnostics", "ShowLog", "App log", "error diagnostics export log viewer");

        Add("about", "About", "About", "MeshCore-XCAN version credits developer github source licence GPL support");
        return targets;
    }
}
