using CommunityToolkit.Mvvm.ComponentModel;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

/// <summary>Shared display preferences and the public Beacon centre. No radio or PC location.</summary>
public sealed partial class CartoViewModel : ViewModelBase
{
    public static bool Available => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        || OperatingSystem.IsLinux() || OperatingSystem.IsAndroid();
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

    // A drag updates both cards immediately. Write only when the gesture finishes.
    // The full map and wallpaper continue using the published region coordinates.
    private CartoMiniViewport? _savedView;
    internal CartoMiniViewport? MiniView { get; private set; }
    internal event Action? MiniViewChanged;

    internal void MoveMini(CartoMiniViewport? view)
    {
        if (MiniView == view) return;
        MiniView = view;
        MiniViewChanged?.Invoke();
    }

    internal void SaveMini()
    {
        var code = Region;
        if (code.Length == 0 || code != BeaconViewModel.CurrentRegion || MiniView == _savedView) return;
        // Other settings can flush on a worker. Replace the dictionary rather
        // than mutating an object being serialized by a background save.
        var previous = Core.Settings.Current.CartoMiniViews;
        Dictionary<string, CartoMiniViewport> updated = previous is null ? [] : new(previous);
        if (MiniView is { } view) updated[code] = view;
        else updated.Remove(code);
        try
        {
            Core.Settings.Update(s => s.CartoMiniViews = updated.Count == 0 ? null : updated);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Core.Settings.Current.CartoMiniViews = previous;
            Main.ShowToast("CartoMini", L.T("Could not save the map position. Check the profile folder."));
        }
    }

    internal void Refresh()
    {
        if (!Available) return;
        var s = Core.Settings.Current;
        Hours = s.CartoRouteHours is 1 or 6 or 24 ? s.CartoRouteHours : 0;
        var code = BeaconViewModel.CurrentRegion;
        bool newRegion = code != Region;
        if (newRegion)
        {
            Region = code;
            Centre(BeaconRegion.Offline.FirstOrDefault(r => r.Code == code));
            if (code.Length > 0 && !double.IsFinite(Latitude) && !TileService.Instance.OfflineOnly)
                _ = LookupAsync(code);
        }
        var saved = s.CartoMiniViews?.GetValueOrDefault(code);
        // Ignore unrelated settings saves while the pointer is moving.
        if (newRegion || saved != _savedView)
        {
            _savedView = saved;
            MoveMini(saved is { Latitude: >= -MapMath.MaxLatitude and <= MapMath.MaxLatitude,
                Longitude: >= -180 and <= 180, ZoomOffset: >= -18 and <= 18 } ? saved : null);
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
