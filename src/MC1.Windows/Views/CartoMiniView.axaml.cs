using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class CartoMiniView : UserControl
{
    private IPointer? _drag;
    private Point _last;
    private IDisposable? _save;

    public CartoMiniView()
    {
        InitializeComponent();
        Gestures.PointerPressed += (_, e) =>
        {
            if (_drag != null || !e.GetCurrentPoint(Gestures).Properties.IsLeftButtonPressed) return;
            _last = e.GetPosition(Surface);
            _drag = e.Pointer;
            e.Pointer.Capture(Gestures);
            Gestures.Focus();
            e.Handled = true;
        };
        Gestures.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _drag) return;
            var point = e.GetPosition(Surface);
            Surface.PanBy(point.X - _last.X, point.Y - _last.Y);
            _last = point;
            e.Handled = true;
        };
        Gestures.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _drag) return;
            e.Pointer.Capture(null);
            EndDrag();
            e.Handled = true;
        };
        Gestures.PointerCaptureLost += (_, _) => EndDrag();
        Gestures.PointerWheelChanged += (_, e) =>
        {
            if (e.Delta.Y == 0) return;
            var at = e.GetPosition(Surface);
            Surface.ZoomBy(Math.Clamp(e.Delta.Y * .4, -1, 1), at.X, at.Y);
            SaveWhenIdle();
            e.Handled = true;
        };
        Gestures.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Shift) return;
            switch (e.Key)
            {
                case Key.Left: Surface.PanBy(30, 0); break;
                case Key.Right: Surface.PanBy(-30, 0); break;
                case Key.Up: Surface.PanBy(0, 30); break;
                case Key.Down: Surface.PanBy(0, -30); break;
                case Key.Add or Key.OemPlus: Surface.ZoomBy(.5); break;
                case Key.Subtract or Key.OemMinus: Surface.ZoomBy(-.5); break;
                case Key.Home: Surface.ResetView(); break;
                default: return;
            }
            SaveWhenIdle();
            e.Handled = true;
        };
        Surface.PropertyChanged += (_, e) =>
        {
            if (e.Property != CartoSurface.HoursProperty && e.Property != CartoSurface.LinkCountProperty) return;
            RouteSummary.Text = Surface.Hours > 0 ? $"{Surface.LinkCount} links · {Surface.Hours}h" : "";
            ToolTip.SetTip(RouteSummary, Surface.Hours > 0 ? RouteSummary.Text : null);
            HistoryButton.Classes.Set("selected", Surface.Hours > 0);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            EndDrag();
            if (_save != null) Commit();
        };
    }

    private void EndDrag()
    {
        if (_drag == null) return;
        _drag = null;
        Commit();
    }

    private void SaveWhenIdle()
    {
        _save?.Dispose();
        _save = DispatcherTimer.RunOnce(Commit, TimeSpan.FromMilliseconds(300));
    }

    private void Commit()
    {
        _save?.Dispose();
        _save = null;
        Surface.SaveView();
    }

    private void ZoomIn(object? sender, RoutedEventArgs e) { Surface.ZoomBy(.5); Commit(); }
    private void ZoomOut(object? sender, RoutedEventArgs e) { Surface.ZoomBy(-.5); Commit(); }
    private void Reset(object? sender, RoutedEventArgs e) { Surface.ResetView(); Commit(); }
    private void SelectInterval(object? sender, RoutedEventArgs e) => HistoryButton.Flyout?.Hide();

    private void ToggleMotion(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CartoViewModel carto) carto.Paused = !carto.Paused;
    }

    private void Expand(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        this.FindAncestorOfType<ShellView>()?.OpenCarto();
    }
}
