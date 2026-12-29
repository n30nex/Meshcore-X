using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class SettingsViewModel
{
    private SmartAlertOptions _alerts = Core.Settings.Current.SmartAlerts ?? new();
    private static readonly int[] Thresholds = [8, 12, 15, 18];
    private static readonly int[] Intervals = [1, 5, 15, 30, 60];
    public IReadOnlyList<string> SignalThresholdChoices { get; } = Thresholds.Select(v => $"+{v} dB SNR").ToArray();
    public IReadOnlyList<string> AlertIntervalChoices { get; } = Intervals.Select(v => $"{v} min").ToArray();

    public bool PlainMentions
    {
        get => _alerts.PlainMentions;
        set => SaveAlerts(_alerts with { PlainMentions = value });
    }

    public bool ReturningRepeaters
    {
        get => _alerts.ReturningRepeaters;
        set => SaveAlerts(_alerts with { ReturningRepeaters = value });
    }

    public bool FavouriteAdverts
    {
        get => _alerts.FavouriteAdverts;
        set => SaveAlerts(_alerts with { FavouriteAdverts = value });
    }

    public bool StrongSignal
    {
        get => _alerts.StrongSignal;
        set => SaveAlerts(_alerts with { StrongSignal = value });
    }

    public int SignalThresholdIndex
    {
        get => Array.IndexOf(Thresholds, _alerts.SnrThreshold);
        set
        {
            if ((uint)value < Thresholds.Length) SaveAlerts(_alerts with { SnrThreshold = Thresholds[value] });
        }
    }

    public int AlertIntervalIndex
    {
        get => Array.IndexOf(Intervals, _alerts.CooldownMinutes);
        set
        {
            if ((uint)value < Intervals.Length) SaveAlerts(_alerts with { CooldownMinutes = Intervals[value] });
        }
    }

    private void SaveAlerts(SmartAlertOptions next)
    {
        if (_loading || _alerts == next) return;
        Core.Settings.Update(s => s.SmartAlerts = next);
        RefreshSmartAlerts();
    }

    private void RefreshSmartAlerts()
    {
        var next = Core.Settings.Current.SmartAlerts ?? new();
        if (_alerts == next) return;
        _alerts = next;
        OnPropertyChanged(nameof(PlainMentions));
        OnPropertyChanged(nameof(ReturningRepeaters));
        OnPropertyChanged(nameof(FavouriteAdverts));
        OnPropertyChanged(nameof(StrongSignal));
        OnPropertyChanged(nameof(SignalThresholdIndex));
        OnPropertyChanged(nameof(AlertIntervalIndex));
    }
}
