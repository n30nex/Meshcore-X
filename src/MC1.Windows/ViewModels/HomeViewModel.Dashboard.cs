using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class HomeViewModel
{
    private volatile bool _activeHome;
    private bool _disposed, _away;
    private string? _awayRadio;
    private long _since, _until;
    private long _resumedAt = Time.Now();
    private int _generation;
    private AwayActivity _activity = new(0, []);
    private long _pulseTick;
    private IDisposable? _pulseTimer;
    private string? _observedRegion;
    private int? _regionLastCount, _regionChange;
    private IReadOnlyList<RegionalRepeater>? _regionalRows;

    [ObservableProperty] private string _traffic = "";
    [ObservableProperty] private string _reception = "";
    [ObservableProperty] private string _regionalActivity = "";
    [ObservableProperty] private string _awayChats = "";
    [ObservableProperty] private string _awayNodes = "";
    [ObservableProperty] private string _awayRepeaters = "";
    [ObservableProperty] private bool _showAway;
    [ObservableProperty] private bool _receiving;

    private void InitializeDashboard()
    {
        Core.RxLog.EntryAdded += Pulse;
        Track(() =>
        {
            _disposed = true;
            Core.RxLog.EntryAdded -= Pulse;
            StopPulse();
        });
    }

    private void Pulse(RxLogRecord rx)
    {
        if (!_activeHome || rx.RadioId != Core.RadioId || !Core.Messages.AppIsForeground ||
            Core.Messages.ScreenLocked) return;
        var tick = Environment.TickCount64;
        if (tick - Interlocked.Read(ref _pulseTick) < 1500) return;
        Interlocked.Exchange(ref _pulseTick, tick);
        Ui(() =>
        {
            if (_disposed || !_activeHome || rx.RadioId != Core.RadioId ||
                !Appearance.MotionEnabled) return;
            StopPulse();
            Receiving = true;
            _pulseTimer = DispatcherTimer.RunOnce(StopPulse, TimeSpan.FromMilliseconds(450));
        });
    }

    private void StopPulse()
    {
        _pulseTimer?.Dispose();
        _pulseTimer = null;
        Receiving = false;
    }

    internal void RememberAway(bool flush = false)
    {
        if (_away || Core.RadioId is not { } radio) return;
        _away = true;
        try { Core.Settings.RememberForeground(radio, Time.Now(), flush); }
        catch (Exception ex) { Core.Log.Warn("Home", ex.Message); }
    }

    internal void ReturnedToApp()
    {
        if (!_away || Core.Messages.ScreenLocked) return;
        _away = false;
        // Opening Home minutes after resuming must not count new foreground traffic.
        _resumedAt = Time.Now();
        _awayRadio = null;
        if (_activeHome) RefreshAway();
    }

    private void RefreshAway()
    {
        if (_disposed || !_activeHome || _away || _awayRadio == Core.RadioId) return;
        var generation = ++_generation;
        _awayRadio = Core.RadioId;
        _activity = new(0, []);
        _since = _until = 0;
        ShowAway = false;
        if (_awayRadio is not { } radio || Core.Settings.Current.LastForeground?.GetValueOrDefault(radio) is not > 0) return;
        var until = _resumedAt;
        var since = Core.Settings.Current.LastForeground[radio];
        if (since >= until) return;
        _since = since;
        _until = until;
        UpdateAwayChats();
        _ = ReadAwayAsync(radio, since, until, generation);
    }

    private async Task ReadAwayAsync(string radio, long since, long until, int generation)
    {
        var db = Core.Db;
        try
        {
            var activity = await Task.Run(() => db.ReadAway(radio, since, until));
            if (_disposed || generation != _generation || radio != Core.RadioId) return;
            _activity = activity;
            UpdateAwayChats();
        }
        catch (Exception ex) { Core.Log.Warn("Home", ex.Message); }
    }

    private void UpdateAwayChats()
    {
        if (_since == 0 || _awayRadio != Core.RadioId)
        {
            ShowAway = false;
            return;
        }
        var chats = Main.Chats.ItemsRadioId != _awayRadio ? [] : Main.Chats.AllItems
            .Where(c => !c.IsMuted && c.IsUnread && c.SortKey > _since && c.SortKey <= _until)
            .OrderByDescending(c => c.HasMentions).ThenByDescending(c => c.SortKey).ToArray();
        AwayChats = chats.Length == 0 ? "" : L.Plural(chats.Length, "{0:N0} unread chat", "{0:N0} unread chats") + " · " +
            string.Join(", ", chats.Take(3).Select(c => c.Title));
        AwayNodes = _activity.NewNodes == 0 ? "" : L.Plural(_activity.NewNodes, "{0:N0} new node", "{0:N0} new nodes");
        AwayRepeaters = _activity.Returned.Count == 0 ? "" : L.F("{0:N0} heard again · ", _activity.Returned.Count) +
            string.Join(", ", _activity.Returned.Take(3).Select(r => r.Name));
        ShowAway = chats.Length + _activity.NewNodes + _activity.Returned.Count > 0;
    }

    [RelayCommand]
    private void DismissAway()
    {
        _generation++;
        _since = 0;
        ShowAway = false;
    }

    [RelayCommand]
    private void OpenDiscovered()
    {
        Main.Navigate(Page.Contacts);
        Main.Contacts.Segment = ContactSegment.Discover;
    }

    [RelayCommand]
    private Task OpenReturned()
    {
        if (_awayRadio != Core.RadioId || _activity.Returned.Count == 0) return Task.CompletedTask;
        return OpenRepeater(new HomeRepeater(_activity.Returned[0], 0, "", 0));
    }

    private void UpdateHealth(MapSnapshot? snapshot)
    {
        if (snapshot?.Activity.A is not { } sample)
        {
            Traffic = Reception = "";
            return;
        }
        Traffic = HomeDashboard.Traffic(sample.HourlyPackets);
        Reception = sample.Counts.MedianSnr is double median
            ? L.F("Radio · {0:+0.#;-0.#;0} dB median SNR · 24 h", median) : L.T("No radio signal readings yet");
    }

    private void RefreshRegion()
    {
        // Count active repeaters at each refresh. Last-seen data cannot reconstruct
        // the previous hour, so show a delta only after two actual Beacon snapshots.
        if (_observedRegion != Regional.Region || !Regional.Enabled)
        {
            _observedRegion = Regional.Region;
            _regionalRows = null;
            _regionChange = _regionLastCount = null;
        }
        if (!Regional.Enabled || Regional.Recent == "—")
        {
            RegionalActivity = "";
            return;
        }
        var now = DateTimeOffset.UtcNow;
        if (!ReferenceEquals(Regional.Rows, _regionalRows))
        {
            var count = Regional.Rows.Count(r => r.Node.RegionLastHeard >= now.AddHours(-1) && r.Node.RegionLastHeard <= now);
            _regionalRows = Regional.Rows;
            _regionChange = count - _regionLastCount;
            _regionLastCount = count;
        }
        RegionalActivity = Regional.Region + " · " + L.Plural(_regionLastCount.GetValueOrDefault(), "{0:N0} repeater heard in 1 h", "{0:N0} repeaters heard in 1 h") +
            (_regionChange is int delta ? L.F(" · {0:+#,0;-#,0;±0} since last check", delta) : "");
    }
}
