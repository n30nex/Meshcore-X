using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class PathComparisonView : UserControl
{
    private PathComparisonViewModel? _vm;
    private bool _fitPending;
    private RenderTargetBitmap? _image;
    internal bool StartWithPreview { get; init; }

    public PathComparisonView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => { if (_vm is not null) Bind(DataContext as PathComparisonViewModel); };
        Map.SizeChanged += (_, _) => { if (_fitPending) Fit(); };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (OperatingSystem.IsAndroid() || this.FindAncestorOfType<MobileDialogs>() is not null
            || this.FindAncestorOfType<MobileShell>() is not null)
        {
            Surface.Classes.Set("phoneComparison", true);
            Surface.Margin = new Thickness(10, 2, 10, 10);
            PathSelectors.ColumnDefinitions = new ColumnDefinitions("*");
            PathSelectors.RowDefinitions = new RowDefinitions("Auto,Auto");
            PathSelectors.RowSpacing = 8;
            Grid.SetColumn(SecondPath, 0);
            Grid.SetRow(SecondPath, 1);
            foreach (var option in new[] { Estimates, Delay })
                if (option.Content is string label)
                    option.Content = new TextBlock { Text = label, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        }
        Bind(DataContext as PathComparisonViewModel);
        if (StartWithPreview) ShowPreview();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Bind(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Bind(PathComparisonViewModel? vm)
    {
        if (_vm is not null) _vm.PropertyChanged -= ChangedPair;
        _vm = vm;
        if (vm is null) { ClearImage(); return; }
        vm.PropertyChanged += ChangedPair;
        ShowPair();
    }

    private void ChangedPair(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(PathComparisonViewModel.Pair)) ShowPair();
    }

    private void ShowPair()
    {
        if (_vm is null) return;
        Map.SelectedMarker = null;
        Map.ShowLabels = _vm.Pair.Markers.Count <= 8;
        Display(_vm.Pair.Lines.Count == 0 && !(_vm.ShowEstimates && _vm.Pair.HasMap));
    }

    private void Display(bool diagram)
    {
        Schematic.IsVisible = diagram;
        MapPanel.IsVisible = !diagram;
        SwitchView.Content = diagram ? "Show map" : "Show schematic";
        if (diagram) DrawDiagram(false);
        else
        {
            ClearImage();
            _fitPending = true;
            Fit();
        }
    }

    private void Fit()
    {
        if (_vm?.Pair.Markers is not { Count: > 0 } points || Map.Bounds.Width < 1 || Map.Bounds.Height < 1) return;
        _fitPending = false;
        var north = points.Max(p => p.Latitude);
        var south = points.Min(p => p.Latitude);
        var west = points.Min(p => p.Longitude);
        var east = points.Max(p => p.Longitude);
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
    private void ToggleDiagram(object? sender, RoutedEventArgs e) => Display(!Schematic.IsVisible);

    private void ClearImage()
    {
        PreviewImage.Source = Schematic.Source = null;
        _image?.Dispose();
        _image = null;
    }

    private void DrawDiagram(bool preview)
    {
        if (_vm is null) return;
        ClearImage();
        _image = PathDiagramRenderer.Draw(_vm.Export(preview && Delay.IsChecked == true));
        if (preview)
        {
            PreviewImage.Source = _image;
            Result.Text = "";
        }
        else Schematic.Source = _image;
    }

    private void ChangeDelay(object? sender, RoutedEventArgs e)
    {
        if (_vm != null && Preview.IsVisible) DrawDiagram(true);
    }

    private void OpenPreview(object? sender, RoutedEventArgs e) => ShowPreview();

    private void ShowPreview()
    {
        Delay.IsChecked = false;
        Comparison.IsVisible = false;
        Preview.IsVisible = true;
        DrawDiagram(true);
        Delay.Focus();
    }

    private void ClosePreview(object? sender, RoutedEventArgs e)
    {
        Preview.IsVisible = false;
        Comparison.IsVisible = true;
        ClearImage();
        if (Schematic.IsVisible) DrawDiagram(false);
    }

    private async void Save(object? sender, RoutedEventArgs e)
    {
        if (!Preview.IsVisible || _image is null) return;
        SaveButton.IsEnabled = false;
        try
        {
            // Encode exactly the displayed pixels before yielding to the file picker.
            using var bytes = new MemoryStream();
            _image.Save(bytes);
            var file = await AppHost.Dialogs.PickSaveFile("Save anonymous diagram", "MeshCore-XCAN-paths.png", "png", "PNG image");
            if (file is null) return;
            await AppHost.Dialogs.WriteBytes(file, bytes.ToArray());
            Result.Text = "PNG saved locally.";
        }
        catch (Exception ex)
        {
            await AppHost.Dialogs.ShowError("Could not save PNG", ex.Message);
        }
        finally { SaveButton.IsEnabled = true; }
    }
}
