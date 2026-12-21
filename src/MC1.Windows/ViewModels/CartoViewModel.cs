using CommunityToolkit.Mvvm.ComponentModel;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

/// <summary>Shared display preferences and the public Beacon centre. No radio or PC location.</summary>
public sealed partial class CartoViewModel : ViewModelBase
{
    public static bool Available =>
#if XCAN_CARTO_PREVIEW
        OperatingSystem.IsWindows();
#else
        false;
#endif
    public MainWindowViewModel Main { get; }
    public IReadOnlyList<string> Intervals { get; } = ["Routes off", "Routes · 1 h", "Routes · 6 h", "Routes · 24 h"];
    private static readonly int[] Windows = [0, 1, 6, 24];
    [ObservableProperty] private string _region = "";
    [ObservableProperty] private double _latitude = double.NaN;
    [ObservableProperty] private double _longitude = double.NaN;
    [ObservableProperty] private bool _showHome;
    [ObservableProperty] private bool _showChats;
    [ObservableProperty] private bool _wallpaper;
    [ObservableProperty] private bool _paused;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Active))] private bool _expanded;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Active))] private bool _foreground = true;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RouteIndex))] private int _hours;
    public bool Active => Available && Foreground && !Expanded;
    public int RouteIndex
    {
        get => Array.IndexOf(Windows, Hours);
        set
        {
            if ((uint)value >= Windows.Length || Hours == Windows[value]) return;
            Core.Settings.Update(s => s.CartoRouteHours = Windows[value]);
        }
    }

    internal CartoViewModel(MainWindowViewModel main)
    {
        Main = main;
        Refresh();
    }

    internal void Refresh()
    {
        if (!Available) return;
        var s = Core.Settings.Current;
        Hours = s.CartoRouteHours is 1 or 6 or 24 ? s.CartoRouteHours : 0;
        var code = BeaconViewModel.CurrentRegion;
        if (code != Region)
        {
            Region = code;
            Centre(BeaconRegion.Offline.FirstOrDefault(r => r.Code == code));
            if (code.Length > 0 && !double.IsFinite(Latitude) && !TileService.Instance.OfflineOnly)
                _ = LookupAsync(code);
        }
        bool resolved = double.IsFinite(Latitude) && double.IsFinite(Longitude);
        ShowHome = resolved && s.CartoHome;
        ShowChats = resolved && s.CartoChats;
        Wallpaper = resolved && s.BackgroundStyle == WorkspaceBackdrop.Carto;
    }

    private void Centre(BeaconRegion? centre)
    {
        Latitude = centre?.Latitude ?? double.NaN;
        Longitude = centre?.Longitude ?? double.NaN;
    }

    private async Task LookupAsync(string code)
    {
        try
        {
            var directory = await new BeaconService().GetRegionsAsync();
            if (Region != code) return;
            Centre(directory.FirstOrDefault(r => r.Code == code));
            Refresh();
        }
        catch (BeaconException) { } // Retain Local activity without a published centre.
        catch (OperationCanceledException) { }
    }

    internal event Action? CloseRequested;
    internal void Dismiss()
    {
        if (Expanded) CloseRequested?.Invoke();
    }
}
