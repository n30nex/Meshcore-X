using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

/// <summary>One native monitoring surface across every host, with optional full CartoLite.</summary>
public partial class CartoExpandedView : UserControl
{
    private static readonly int[] ReplayWindows = [0, 1, 24, 168];
    private static readonly int[] Durations = [1, 2, 4, 8];
    private static readonly string?[] Types = [null, "Text", "Advert", "ACK", "Trace", "Other"];
    private CartoViewModel? _state;
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(5) };
    private string[] _channels = [];
    private bool _sync;
    private CartoSurface Surface => Map.Monitor;
    public event Action? BackRequested;
    public event Action? FullscreenRequested;

    public CartoExpandedView()
    {
        InitializeComponent();
        BackButton.Click += (_, _) => BackRequested?.Invoke();
        FullscreenButton.Click += (_, _) => FullscreenRequested?.Invoke();
        WebButton.Click += (_, _) => ShowWeb();
        ResetView.Click += (_, _) => { Surface.ResetView(); Surface.SaveView(); };
        Plus.Click += (_, _) => { Surface.ZoomBy(.5); Surface.SaveView(); };
        Minus.Click += (_, _) => { Surface.ZoomBy(-.5); Surface.SaveView(); };
        PauseButton.Click += (_, _) => { if (_state is { } state) state.Paused = !state.Paused; };
        ReplayButton.Click += (_, _) => Panel(ReplayPanel, "Playback");
        FilterButton.Click += (_, _) => Panel(FilterPanel, "Traffic");
        LayersButton.Click += (_, _) => Panel(LayerPanel, "Map layers");
        PlacesButton.Click += (_, _) => Panel(PlacesPanel, "Places");
        CloseInspector.Click += (_, _) => HidePanel();
        BindChoices(Ranges, i => { if (_state is { } state) state.RouteIndex = i; });
        BindChoices(Lengths, i =>
        {
            Surface.Persistence = Durations[i];
            Save(s => s.CartoTrailSeconds = Surface.Persistence);
            Mark(Lengths, i);
        });
        BindChoices(Windows, i =>
        {
            Surface.Playback(ReplayWindows[i]);
            HidePanel();
        });
        Night.IsCheckedChanged += (_, _) =>
        {
            if (_sync) return;
            Surface.Night(Night.IsChecked == true);
            Save(s => s.CartoNight = Surface.ShowNight);
        };
        Basemap.ItemsSource = TileService.Layers;
        Basemap.SelectionChanged += (_, _) =>
        {
            if (!_sync && Basemap.SelectedItem is MapLayerInfo layer)
                Surface.LayerId = layer.Id;
        };
        Traffic.ItemsSource = new[] { "All packets", "Messages", "Adverts", "Acknowledgements", "Traces", "Other" };
        foreach (var type in Types)
        {
            if (type == null) continue;
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 4,
                Margin = new Thickness(2, 3, 11, 3) };
            row.Children.Add(new Border
            {
                Background = CartoSurface.PacketColour(type), Width = 11, Height = 11,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), BorderBrush = Brush.Parse("#8509233A")
            });
            row.Children.Add(new TextBlock { Text = type == "Text" ? "Message" : type, FontSize = 12 });
            ColourKey.Children.Add(row);
        }
        Traffic.SelectedIndex = 0;
        Traffic.SelectionChanged += (_, _) => Filter();
        Channels.SelectionChanged += (_, _) => Filter();
        ClearButton.Click += (_, _) =>
        {
            _sync = true;
            Traffic.SelectedIndex = Channels.SelectedIndex = 0;
            _sync = false;
            Surface.Filter(null, null, true);
        };
        Follow.IsCheckedChanged += (_, _) =>
        {
            if (!_sync) Surface.SelectSource(Follow.IsChecked == true);
        };
        PlayButton.Click += (_, _) => Surface.PlayPause();
        ReturnLive.Click += (_, _) => Surface.Playback(0);
        Playhead.PropertyChanged += (_, e) =>
        {
            if (!_sync && e.Property == Slider.ValueProperty) Surface.Seek(Playhead.Value / 1000d);
        };
        SetupPlaces();
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (Inspector.IsVisible || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Slider) return;
            ControlsOverlay.IsVisible = false;
        };
        AddHandler(PointerMovedEvent, (_, _) => Reveal(), RoutingStrategies.Tunnel, true);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (Inspector.IsVisible && e.Source == Map.HitArea) HidePanel();
            Reveal();
        }, RoutingStrategies.Tunnel, true);
        AddHandler(KeyDownEvent, (_, _) => Reveal(), RoutingStrategies.Tunnel, true);
        SizeChanged += (_, e) =>
        {
            WebLabel.IsVisible = e.NewSize.Width >= 510;
            Title.IsVisible = e.NewSize.Width >= 405;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _hide.Stop();
            if (_state != null) _state.PropertyChanged -= StateChanged;
            _state = null;
            Surface.MonitorChanged -= Refresh;
            if (WebHost.Content is CartoLiveView web) web.Close();
            WebHost.Content = null;
        };
    }

    private void ShowWeb()
    {
#if WINDOWS
        if (_state is not { } state || WebHost.IsVisible) return;
        HidePanel();
        _hide.Stop();
        Map.IsVisible = ControlsOverlay.IsVisible = false;
        Map.SetExpandedActive(false);
        var browser = new CartoLiveView();
        browser.BackRequested += () =>
        {
            browser.Close();
            WebHost.Content = null;
            WebHost.IsVisible = false;
            Map.IsVisible = true;
            Map.SetExpandedActive(state.Foreground);
            Refresh();
            Reveal();
        };
        browser.FullscreenRequested += () => FullscreenRequested?.Invoke();
        WebHost.Content = browser;
        WebHost.IsVisible = true;
        browser.Open(state.Region, state.Latitude, state.Longitude, state.Hours);
#else
        AppHost.Dialogs.OpenUrl("https://carto.canadaverse.org/");
#endif
    }

    internal void Open(CartoViewModel state, bool canFullscreen)
    {
        DataContext = _state = state;
        FullscreenButton.IsVisible = canFullscreen;
        Map.ConfigureExpanded();
        Map.SetExpandedActive(state.Foreground);
        state.PropertyChanged += StateChanged;
        Surface.MonitorChanged += Refresh;
        _sync = true;
        Basemap.SelectedItem = TileService.Layer(Surface.LayerId);
        Night.IsChecked = Surface.ShowNight;
        LoadRegions(state.Region);
        LoadPlaces();
        _sync = false;
        Refresh();
        Reveal();
    }

    private void StateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_state == null) return;
        if (e.PropertyName == nameof(CartoViewModel.Foreground))
        {
            Map.SetExpandedActive(_state.Foreground && !WebHost.IsVisible);
            if (_state.Foreground) Reveal();
            else _hide.Stop();
        }
        if (e.PropertyName is nameof(CartoViewModel.RouteIndex) or nameof(CartoViewModel.Foreground)
            or nameof(CartoViewModel.Paused)) Refresh();
    }

    private void Reveal()
    {
        if (WebHost.IsVisible || _state?.Foreground != true) return;
        ControlsOverlay.IsVisible = true;
        _hide.Stop();
        if (!Inspector.IsVisible) _hide.Start();
    }

    private void Panel(StackPanel pane, string title)
    {
        if (Inspector.IsVisible && pane.IsVisible) { HidePanel(); return; }
        _hide.Stop();
        foreach (var p in new[] { FilterPanel, ReplayPanel, LayerPanel, PlacesPanel }) p.IsVisible = p == pane;
        InspectorTitle.Text = title;
        Inspector.IsVisible = true;
        Transport.IsVisible = false;
        Refresh();
    }

    private void HidePanel()
    {
        Inspector.IsVisible = false;
        Transport.IsVisible = true;
        Reveal();
        Refresh();
    }

    private static void BindChoices(StackPanel panel, Action<int> choice)
    {
        for (int i = 0; i < panel.Children.Count; i++)
        {
            int index = i;
            ((Button)panel.Children[i]).Click += (_, _) => choice(index);
        }
    }

    private static void Mark(StackPanel panel, int index)
    {
        for (int i = 0; i < panel.Children.Count; i++) panel.Children[i].Classes.Set("selected", i == index);
    }

    private void Icon(PathIcon target, string key)
    {
        if (this.TryFindResource("Icon." + key, ActualThemeVariant, out var value) && value is Geometry glyph)
            target.Data = glyph;
    }

    private void Filter()
    {
        if (_sync || _state == null) return;
        Surface.Filter(Types[Math.Max(0, Traffic.SelectedIndex)], Channels.SelectedIndex > 0 ? Channels.SelectedItem as string : null);
    }

    private void Refresh()
    {
        if (_sync || _state == null || WebHost.IsVisible) return;
        _sync = true;
        bool replay = Surface.ReplayHours != 0;
        bool local = Surface.Follow;
        Timeline.IsVisible = replay;
        PauseButton.IsVisible = !replay;
        Summary.Text = Surface.Caption;
        var filter = Surface.HasFilters ? " · filtered" : "";
        Detail.Text = $"{Surface.Status} · {Surface.LinkCount} links{filter}";
        if (replay)
        {
            Playhead.Value = Surface.Position * 1000;
            PlayButton.IsEnabled = Playhead.IsEnabled = Surface.ReplayCount != 0;
            Icon(PlayIcon, Surface.Playing ? "Pause" : "Play");
        }
        ReplayButton.Classes.Set("selected", replay || Inspector.IsVisible && ReplayPanel.IsVisible);
        FilterButton.Classes.Set("selected", local || Surface.HasFilters || Inspector.IsVisible && FilterPanel.IsVisible);
        LayersButton.Classes.Set("selected", Inspector.IsVisible && LayerPanel.IsVisible);
        PlacesButton.Classes.Set("selected", Inspector.IsVisible && PlacesPanel.IsVisible);
        Mark(Ranges, _state.RouteIndex);
        Mark(Windows, Array.IndexOf(ReplayWindows, Surface.ReplayHours));
        Mark(Lengths, Array.IndexOf(Durations, Surface.Persistence));
        Coverage.Text = local ? "Your radio’s latest 12,000 receptions, up to seven days. Only resolved hops appear."
            : "Regional playback uses each link’s latest observation. Seven days switches to your radio’s RX log.";
        Follow.IsChecked = local;
        ChannelPanel.IsVisible = local;
        SourceNote.Text = local ? "Matching packets share their first hops. Gaps stay separate."
            : "Similar bursts share a trail. A split can represent separate packets.";
        FocusNote.Text = Surface.Selection is { } selection ? $"Showing connections for {selection}." :
            "Tap a repeater on the map to highlight its connections.";
        ClearButton.IsEnabled = Surface.HasFilters;
        if (local)
        {
            var names = Surface.ChannelNames.ToArray();
            if (!_channels.SequenceEqual(names) || Channels.ItemsSource == null)
            {
                _channels = names;
                Channels.ItemsSource = new[] { "All channels" }.Concat(names).ToArray();
            }
            Channels.SelectedIndex = Array.IndexOf(_channels, Surface.SelectedChannel) + 1;
        }
        _sync = false;
    }

    private bool Save(Action<AppSettings> change)
    {
        try
        {
            AppHost.Core.Settings.Update(change);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _state?.Main.ShowToast("CartoMini", "Could not save map preferences.");
            return false;
        }
    }

    private BeaconRegion[] _regions = [];

    private void LoadRegions(string? selected)
    {
        var saved = AppHost.Core.Settings.Current.CartoFavourites ?? [];
        _regions = BeaconRegion.Offline.Where(r => r.Latitude.HasValue && r.Longitude.HasValue)
            .OrderByDescending(r => saved.Contains(r.Code)).ThenBy(r => r.Code).ToArray();
        Regions.ItemsSource = _regions.Select(r => (saved.Contains(r.Code) ? "★ " : "") + r.Label).ToArray();
        Regions.SelectedIndex = Math.Max(0, Array.FindIndex(_regions, r => r.Code == selected));
        UpdateStar();
    }

    private void UpdateStar()
    {
        if (Regions.SelectedIndex < 0 || Regions.SelectedIndex >= _regions.Length) return;
        var code = _regions[Regions.SelectedIndex].Code;
        bool favourite = AppHost.Core.Settings.Current.CartoFavourites?.Contains(code) == true;
        Icon(StarIcon, favourite ? "Star" : "StarOutline");
        ToolTip.SetTip(Star, favourite ? "Remove favourite" : "Add favourite");
    }

    private void LoadPlaces(string? selected = null)
    {
        string[] names = AppHost.Core.Settings.Current.CartoPlaces?.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
        Places.ItemsSource = names;
        Places.SelectedIndex = names.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(names, selected));
        GoPlace.IsVisible = RemovePlace.IsVisible = Places.IsVisible = names.Length != 0;
    }

    private void SetupPlaces()
    {
        Regions.SelectionChanged += (_, _) => UpdateStar();
        Star.Click += (_, _) =>
        {
            if (Regions.SelectedIndex < 0) return;
            var code = _regions[Regions.SelectedIndex].Code;
            var set = new HashSet<string>(AppHost.Core.Settings.Current.CartoFavourites ?? []);
            if (!set.Add(code)) set.Remove(code);
            Save(s => s.CartoFavourites = set.Order().ToArray());
            LoadRegions(code);
        };
        GoRegion.Click += (_, _) =>
        {
            if (Regions.SelectedIndex < 0) return;
            var r = _regions[Regions.SelectedIndex];
            Surface.Visit(new(r.Latitude!.Value, r.Longitude!.Value, 0));
            HidePanel();
        };
        GoPlace.Click += (_, _) =>
        {
            if (Places.SelectedItem is not string name || AppHost.Core.Settings.Current.CartoPlaces?.GetValueOrDefault(name) is not { } view) return;
            Surface.Visit(view);
            HidePanel();
        };
        RemovePlace.Click += (_, _) =>
        {
            if (Places.SelectedItem is not string name || AppHost.Core.Settings.Current.CartoPlaces is not { } places) return;
            var copy = new Dictionary<string, CartoMiniViewport>(places);
            copy.Remove(name);
            Save(s => s.CartoPlaces = copy.Count == 0 ? null : copy);
            LoadPlaces();
            PlaceNotice.Text = "";
        };
        SavePlace.Click += (_, _) =>
        {
            var name = NewPlace.Text?.Trim();
            if (string.IsNullOrEmpty(name)) { PlaceNotice.Text = "Enter a name."; return; }
            var prior = AppHost.Core.Settings.Current.CartoPlaces;
            Dictionary<string, CartoMiniViewport> places = prior == null ? [] : new(prior);
            if (places.Count >= 48) { PlaceNotice.Text = "Remove a place to save another."; return; }
            if (places.Keys.Contains(name, StringComparer.OrdinalIgnoreCase)) { PlaceNotice.Text = "Choose a different name."; return; }
            places.Add(name, Surface.CurrentView);
            if (!Save(s => s.CartoPlaces = places)) return;
            NewPlace.Text = "";
            LoadPlaces(name);
            PlaceNotice.Text = "Saved on this device.";
        };
    }
}

public partial class CartoMiniView
{
    internal CartoSurface Monitor => Surface;
    internal Border HitArea => Gestures;

    internal void ConfigureExpanded()
    {
        MiniHeader.IsVisible = MiniTools.IsVisible = false;
        Surface.ClearValue(CartoSurface.ActiveProperty);
        Surface.EnableMonitor();
    }

    internal void SetExpandedActive(bool foreground) => Surface.Active = foreground;
}
