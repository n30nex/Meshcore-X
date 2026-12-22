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
    private IPointer? _drag, _second;
    private Point _last, _other, _start;
    private bool _tap;
    private double _startZoom, _startSpan;

    private Point Midpoint => new((_last.X + _other.X) / 2, (_last.Y + _other.Y) / 2);
    private double Span => Math.Max(8, Point.Distance(_last, _other));
    private IDisposable? _save;

    public CartoMiniView()
    {
        InitializeComponent();
        Gestures.PointerPressed += (_, e) =>
        {
            var touch = e.Pointer.Type == PointerType.Touch;
            if (!touch && !e.GetCurrentPoint(Gestures).Properties.IsLeftButtonPressed) return;
            if (touch) e.PreventGestureRecognition();
            if (_drag == null)
            {
                _start = _last = e.GetPosition(Surface);
                _tap = true;
                _drag = e.Pointer;
                if (!touch) Gestures.Focus();
            }
            else if (touch && _drag.Type == PointerType.Touch && e.Pointer != _drag && _second == null)
            {
                _tap = false;
                _second = e.Pointer;
                _other = e.GetPosition(Surface);
                _startSpan = Span;
                _startZoom = Surface.Zoom;
            }
            else return;
            e.Pointer.Capture(Gestures);
            e.Handled = true;
        };
        Gestures.PointerMoved += (_, e) =>
        {
            if (e.Pointer != _drag && e.Pointer != _second) return;
            var before = _second == null ? _last : Midpoint;
            if (e.Pointer == _drag) _last = e.GetPosition(Surface);
            else _other = e.GetPosition(Surface);
            if (Point.Distance(_last, _start) > 5) _tap = false;
            var after = _second == null ? _last : Midpoint;
            Surface.PanBy(after.X - before.X, after.Y - before.Y);
            if (_second != null)
                Surface.ZoomBy(_startZoom + Math.Log2(Span / _startSpan) - Surface.Zoom, after.X, after.Y);
            e.Handled = true;
        };
        Gestures.PointerReleased += (_, e) =>
        {
            if (e.Pointer != _drag && e.Pointer != _second) return;
            if (_tap && e.Pointer == _drag) Surface.FocusRelay(e.GetPosition(Surface));
            _tap = false;
            EndPointer(e.Pointer);
            if (e.Pointer.Captured == Gestures) e.Pointer.Capture(null);
            e.Handled = true;
        };
        Gestures.PointerCaptureLost += (_, e) => EndPointer(e.Pointer);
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
            var first = _drag;
            var second = _second;
            _drag = _second = null;
            if (first?.Captured == Gestures) first.Capture(null);
            if (second?.Captured == Gestures) second.Capture(null);
            if (first != null || _save != null) Commit();
        };
    }

    private void EndPointer(IPointer pointer)
    {
        if (pointer != _drag && pointer != _second) return;
        // Continue panning from the remaining finger. Persist once, on final release.
        if (pointer == _drag)
        {
            _drag = _second;
            _last = _other;
        }
        _second = null;
        if (_drag == null) Commit();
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
