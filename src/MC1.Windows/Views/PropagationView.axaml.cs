using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class PropagationView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private PropagationViewModel? _vm;
    private PropagationStep? _followedStep;
    private bool _attached;
    private bool _fitPending;

    public PropagationView()
    {
        InitializeComponent();
        // Pause as soon as a thumb or list item is pressed, before the next timer tick can move it.
        Scrubber.AddHandler(PointerPressedEvent, PauseOnPress, RoutingStrategies.Tunnel);
        Arrivals.AddHandler(PointerPressedEvent, PauseOnPress, RoutingStrategies.Tunnel);
        _timer.Tick += (_, _) =>
        {
            var seconds = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            _vm?.Advance(seconds);
        };
        SizeChanged += (_, _) => Sidebar.IsVisible = Bounds.Width >= 720;
        DataContextChanged += (_, _) => { if (_attached) Bind(DataContext as PropagationViewModel); };
        Map.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty && _fitPending) Fit();
            if (e.Property == MapControl.CenterLatitudeProperty || e.Property == MapControl.CenterLongitudeProperty ||
                e.Property == MapControl.ZoomProperty || e.Property == BoundsProperty) DrawPacket();
        };
    }

    private void PauseOnPress(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is { } vm && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) vm.Playing = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        Bind(DataContext as PropagationViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        Bind(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Bind(PropagationViewModel? vm)
    {
        _timer.Stop();
        _clock.Reset();
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnPlaybackChanged;
            _vm.Playing = false;
        }
        _vm = vm;
        _followedStep = null;
        Packet.IsVisible = false;
        if (vm is null || !vm.HasRoutes) return;
        Map.ShowLabels = vm.Markers.Count <= 6;
        _fitPending = true;
        Fit();
        vm.PropertyChanged += OnPlaybackChanged;
        if (!vm.Playing && vm.Position == 0 && (AppHost.SystemAnimationsEnabled?.Invoke() ?? true)) vm.Playing = true;
        else SyncTimer();
        DrawPacket();
    }

    private void OnPlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PropagationViewModel.Playing)) SyncTimer();
        if (e.PropertyName == nameof(PropagationViewModel.SelectedIndex))
        {
            Map.SelectedMarker = null;
            Map.ShowLabels = _vm!.Markers.Count <= 6;
        }
        if (e.PropertyName is nameof(PropagationViewModel.Position) or nameof(PropagationViewModel.ShowMap))
        {
            DrawPacket();
            FollowSchematic();
        }
    }

    private void FollowSchematic()
    {
        if (_vm is not { ShowMap: false } vm || vm.Steps.Count == 0)
        {
            _followedStep = null;
            return;
        }
        var index = (int)Math.Round(vm.Progress * (vm.Steps.Count - 1));
        var step = vm.Steps[index];
        if (_followedStep == step) return;
        _followedStep = step;
        // Wait until the list is laid out when switching to an unlocated route.
        Dispatcher.UIThread.Post(() =>
        {
            if (_followedStep == step) Stages.ContainerFromIndex(index)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void SyncTimer()
    {
        if (_vm?.Playing == true)
        {
            _clock.Restart();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            _clock.Reset();
        }
    }

    // A moving overlay avoids rebuilding map tiles, labels and polylines on every tick.
    private void DrawPacket()
    {
        if (_vm is not { ShowMap: true } vm || vm.Points.Count == 0 || vm.Progress >= 1)
        {
            Packet.IsVisible = false;
            return;
        }
        var points = vm.Points;
        var scaled = vm.Progress * (points.Count - 1);
        var index = (int)Math.Floor(scaled);
        var from = points[index];
        var to = points[Math.Min(index + 1, points.Count - 1)];
        var fraction = scaled - index;
        if (!from.ConnectsTo(to))
        {
            // Briefly highlight a known endpoint, with no motion across gaps.
            if (fraction < 0.25 && from.Located) to = from;
            else if (fraction > 0.75 && to.Located) from = to;
            else { Packet.IsVisible = false; return; }
        }
        var a = Map.ToScreen(from.Location.Lat, from.Location.Lon);
        var b = Map.ToScreen(to.Location.Lat, to.Location.Lon);
        Canvas.SetLeft(Packet, a.X + (b.X - a.X) * fraction - 15);
        Canvas.SetTop(Packet, a.Y + (b.Y - a.Y) * fraction - 15);
        Packet.IsVisible = true;
    }

    private void Fit()
    {
        if (_vm?.AllLocated is not { Length: > 0 } points || Map.Bounds.Width < 1 || Map.Bounds.Height < 1) return;
        _fitPending = false;
        var north = points.Max(p => p.Location.Lat);
        var south = points.Min(p => p.Location.Lat);
        var west = points.Min(p => p.Location.Lon);
        var east = points.Max(p => p.Location.Lon);
        var (_, y0) = MapMath.ToPixel(north, west, 1);
        var (_, y1) = MapMath.ToPixel(south, east, 1);
        Map.CenterLatitude = MapMath.FromPixel(0, (y0 + y1) / 2, 1).Lat;
        Map.CenterLongitude = (west + east) / 2;
        var padding = Math.Min(72, Math.Min(Map.Bounds.Height, Map.Bounds.Width) * 0.28);
        Map.Zoom = Math.Min(14, MapMath.FitZoom(north, south, west, east, Map.Bounds.Width, Map.Bounds.Height, padding));
    }

    private void FitAll(object? sender, RoutedEventArgs e) => Fit();
    private void ZoomIn(object? sender, RoutedEventArgs e) => Map.ZoomBy(1);
    private void ZoomOut(object? sender, RoutedEventArgs e) => Map.ZoomBy(-1);
}
