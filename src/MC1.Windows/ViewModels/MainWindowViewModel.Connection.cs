using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class MainWindowViewModel
{
#if XCAN_PATCH_PREVIEW
    public string ProductCaption => MC1.Core.Services.XcanBuild.Title["MeshCore-XCAN ".Length..];
#elif XCAN_UPDATER_PREVIEW
    public string ProductCaption => "Updater Preview";
#elif XCAN_UI_PREVIEW
    public string ProductCaption => "UI Preview 8";
#elif XCAN_CARTO_PREVIEW
    public string ProductCaption => "1.6.5 Preview 2";
#elif XCAN_16_PREVIEW
    public string ProductCaption => "1.6 Preview 3";
#elif XCAN_15_PREVIEW
    public string ProductCaption => "1.5 Preview 3";
#elif XCAN_PERFORMANCE_PREVIEW
    public string ProductCaption => "Perf Preview 8";
#else
    public string ProductCaption => AppHost.BuildVersion;
#endif

    public string AccessibleConnection => HasBattery
        ? $"Radio and Beacon, {ConnectionSummary}, {BatteryText}, {RegionCode}"
        : $"Radio and Beacon, {ConnectionSummary}, {RegionCode}";

    [ObservableProperty] private bool _connectionOpen;
    [ObservableProperty] private bool _radioReady;
    [ObservableProperty] private bool _canRetryConnection;
    [RelayCommand] private void RetryConnection() => Core.RetryConnectionNow();
    [ObservableProperty] private string _clockSummary = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleConnection))] private string _connectionSummary = "";
    [ObservableProperty] private bool _needsAttention;
    [ObservableProperty] private bool _buzzerAvailable;
    [ObservableProperty] private bool _buzzerBusy;
    [ObservableProperty] private string _buzzerLabel = "";
    [ObservableProperty] private string _buzzerAction = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(AccessibleConnection))] private string _regionCode = "";
    private MeshCoreSession? _buzzerSession;
    private string? _confirmedBuzzer;
    private int _request;

    [RelayCommand] private void ToggleConnection() => ConnectionOpen = !ConnectionOpen;
    [RelayCommand] public void CloseConnection() => ConnectionOpen = false;

    partial void OnConnectionOpenChanged(bool value)
    {
        if (value) Search.Close();
        UpdateConnection();
    }

    private void UpdateConnection()
    {
        RadioReady = Core.IsReady;
        CanRetryConnection = Core.CanRetryNow;
        RegionCode = BeaconViewModel.CurrentRegion is { Length: > 0 } region ? region : L.T("Choose region");
        ConnectionSummary = Core.Status switch
        {
            LinkStatus.Ready => Core.RadioNickname(Core.RadioId) ?? (Core.SelfInfo?.Name is { Length: > 0 } name ? name : L.T("Connected")),
            LinkStatus.Failed => L.T("Connection failed"),
            LinkStatus.Disconnected => L.T("Offline"),
            LinkStatus.Reconnecting => L.T("Reconnecting…"),
            LinkStatus.Syncing => L.T("Syncing…"),
            _ => L.T("Connecting…")
        };
        var clock = RadioReady ? Core.ClockReading : null;
        ClockSummary = clock switch
        {
            null => L.T("Not checked"),
            { WithinTolerance: true } => L.T("In sync"),
            _ when Core.CanRepairClock => L.F("{0} ahead", clock.AheadBy),
            _ => clock.Message
        };
        NeedsAttention = BeaconError || Core.Status == LinkStatus.Failed || clock?.WithinTolerance == false ||
            (RadioReady && (ContactsFull || Core.SyncFailedAt.HasValue));
        // CLI support alone does not promise a buzzer. Never probe a companion
        // on panel open. The user can explicitly check before a change is offered.
        var next = ConnectionOpen && RadioReady && Core.Capabilities is { SupportsRadioCli: true }
            ? Core.Session : null;
        if (next == _buzzerSession) return;
        _request++;
        _buzzerSession = next;
        _confirmedBuzzer = null;
        BuzzerAvailable = next != null;
        BuzzerBusy = false;
        BuzzerLabel = L.T("Radio buzzer");
        BuzzerAction = L.T("Check");
    }

    [RelayCommand]
    private Task ChangeBuzzer()
    {
        if (!BuzzerAvailable || BuzzerBusy || _buzzerSession is not { } s || !Core.IsReady || Core.Session != s)
            return Task.CompletedTask;
        // A failed read is always retried as a read. Never guess the next state.
        return CheckBuzzerAsync(s, _confirmedBuzzer);
    }

    private async Task CheckBuzzerAsync(MeshCoreSession s, string? expected)
    {
        int request = ++_request;
        bool Current() => ConnectionOpen && request == _request && Core.Session == s && Core.IsReady;
        BuzzerBusy = true;
        BuzzerAction = L.T("Checking…");
        BuzzerLabel = L.T("Radio buzzer");
        try
        {
            string? value = await s.GetRadioCliValueAsync("buzzer");
            if (!Current()) return;
            if (value is not ("on" or "off"))
            {
                _confirmedBuzzer = null;
                BuzzerAvailable = false;
                ShowToast(L.T("Radio buzzer"), L.T("This radio did not report a buzzer setting."));
                return;
            }
            // A physical button press or another client may have changed it since the menu opened.
            if (expected != null && value == expected)
            {
                var desired = value == "on" ? "off" : "on";
                await s.SetRadioCliValueAsync("buzzer", desired);
                if (!Current()) return;
                value = await s.GetRadioCliValueAsync("buzzer");
                if (!Current()) return;
                if (value != desired) throw new InvalidOperationException();
            }
            _confirmedBuzzer = value;
            BuzzerLabel = value == "on" ? L.T("Radio buzzer on") : L.T("Radio buzzer muted");
            BuzzerAction = value == "on" ? L.T("Mute") : L.T("Unmute");
        }
        catch (Exception) when (request != _request) { }
        catch (Exception)
        {
            _confirmedBuzzer = null;
            BuzzerLabel = L.T("Buzzer status unavailable");
            BuzzerAction = L.T("Retry");
        }
        finally { if (request == _request) BuzzerBusy = false; }
    }

    [RelayCommand]
    private async Task SyncPanelClock()
    {
        if (!Core.IsReady) return;
        if (Core.CanRepairClock)
        {
            CloseConnection();
            Navigate(Page.Radio);
            await Radio.ReviewClockCommand.ExecuteAsync(null);
            return;
        }
        var session = Core.Session;
        await Guard(async () =>
        {
            var result = await Core.Device.SyncClockAsync();
            if (session == Core.Session && ConnectionOpen)
                ClockSummary = result.WithinTolerance ? L.T("In sync") : result.Message;
        }, L.T("Clock"));
    }
}
