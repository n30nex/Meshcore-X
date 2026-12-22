using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Avalonia.Input;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class MapView : UserControl
{
    private MapViewModel? _bound;
    private bool _attached;

    public MapView()
    {
        InitializeComponent();
        LiveCarto.IsVisible = CartoViewModel.Available;
        LiveCarto.Click += (_, _) => this.FindAncestorOfType<ShellView>()?.OpenCarto();
        AttachedToVisualTree += (_, _) => { _attached = true; Bind(DataContext as MapViewModel); };
        DetachedFromVisualTree += (_, _) => { _attached = false; Bind(null); };
        Map.PointerLocationChanged += (lat, lon) =>
        {
            if (DataContext is MapViewModel { LayersOpen: true } vm)
                vm.PointerText = string.Create(CultureInfo.InvariantCulture, $"{lat:0.00000}, {lon:0.00000}");
        };
        Map.MapContextRequested += ShowContextMenu;
        SizeChanged += (_, e) =>
        {
            if (this.FindAncestorOfType<MobileShell>() != null)
                FitPhone(e.NewSize, e.PreviousSize.Width);
        };
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && DataContext is MapViewModel vm) vm.RunSearchCommand.Execute(null);
        };
    }

    private async void ReplayRoute(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is MapViewModel vm && vm.CreateReplay() is { } replay)
            await ShellView.ShowReplayAsync(this, replay);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_attached) Bind(DataContext as MapViewModel);
    }

    private void Bind(MapViewModel? vm)
    {
        if (SurveyPicker.IsVisible) FinishPositionChoice(false);
        if (_bound != null)
        {
            _bound.VisibleBounds = null;
            _bound.SelectionArea = null;
            _bound.ViewportSize = null;
            _bound.ToolbarSize = null;
        }
        _bound = vm;
        if (vm != null)
        {
            vm.VisibleBounds = () => Map.VisibleBounds();
            vm.SelectionArea = () => Map.SelectionBounds();
            vm.ViewportSize = () => (Map.Bounds.Width, Map.Bounds.Height);
            vm.ToolbarSize = () => ShowTools.IsChecked == true ? (MapTools.Bounds.Width, MapTools.Bounds.Height) : (0, 0);
        }
    }

    private void FitPhone(Size size, double previousWidth)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (previousWidth <= 0) ShowTools.IsChecked = false;
        MapPage.Classes.Set("phone", true);
        // Leave the map rail and style picker reachable on compact phones.
        LiveCartoLabel.IsVisible = size.Width >= 400;
        LiveCarto.Padding = new Thickness(9, 6);
        LiveCarto.MinHeight = LiveCarto.MinWidth = 48;
        MapStylePicker.MinWidth = Math.Clamp(size.Width - 126, 120, 186);
        MapRail.Margin = new Thickness(4);
        MapRail.Padding = new Thickness(2);
        MapTools.Margin = new Thickness(4, 4, 62, 6);
        ToolCard.Padding = new Thickness(5);
        // History and antenna experiments currently require a desktop window.
        ActivityTools.IsVisible = false;
        if (SearchRow.RowDefinitions.Count == 0)
        {
            SearchRow.RowDefinitions = new RowDefinitions("Auto,Auto");
            SearchRow.RowSpacing = 4;
            SearchBox.MinHeight = LayersButton.MinHeight = 48;
            Grid.SetColumn(LayersButton, 0);
            Grid.SetColumnSpan(LayersButton, 3);
            Grid.SetRow(LayersButton, 1);
        }
        ToolCard.Width = Math.Clamp(size.Width - MapTools.Margin.Left - MapTools.Margin.Right, 1, 342);
        SelectionCard.Width = Math.Clamp(size.Width - 16, 1, 340);
        SelectionCard.Margin = new Thickness(8);
        SelectionCard.MaxHeight = size.Height * 0.55;

        // On a phone the download frame must stay visible above the sheet.
        var narrow = size.Width < 650;
        DownloadCard.Width = Math.Clamp(size.Width - 16, 1, 330);
        DownloadCard.MaxHeight = narrow ? size.Height * 0.48 : Math.Max(1, size.Height - 16);
        DownloadCard.VerticalAlignment = narrow ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        DownloadCard.Margin = narrow ? new Thickness(8) : new Thickness(8, 8, 76, 8);
        Map.SelectionInset = narrow
            ? new Thickness(12, 12, 76, DownloadCard.MaxHeight + 16)
            : new Thickness(24, 24, 424, 24);
    }

    private void FitVisibleLayers(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_bound is not { } vm) return;
        if (Bounds.Width < 650 && (vm.RelayVisible || vm.SurveyVisible)) ShowTools.IsChecked = false;
        vm.FitLayersCommand.Execute(null);
    }

    private void ChooseSurveyPosition(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_bound is not { SurveyVisible: true, SurveyRecording: false, UseSurveyGps: false } vm) return;
        vm.SelectedMarker = null;
        MapChrome.SetCurrentValue(IsVisibleProperty, false);
        SurveyPicker.IsVisible = true;
        ConfirmSpot.Focus();
    }

    private void CancelSurveyPosition(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => FinishPositionChoice(false);
    private void ConfirmSurveyPosition(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => FinishPositionChoice(true);

    private void FinishPositionChoice(bool confirm)
    {
        if (_bound is { } vm)
        {
            vm.SelectedMarker = null;
            if (confirm && vm.SurveyVisible && !vm.SurveyRecording && !vm.UseSurveyGps)
                vm.UseMapCentreCommand.Execute(null);
        }
        SurveyPicker.IsVisible = false;
        MapChrome.SetCurrentValue(IsVisibleProperty, _bound?.FieldMode != true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SurveyPicker.IsVisible)
        {
            FinishPositionChoice(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _bound is { FieldMode: true } vm)
        {
            vm.FieldCommand.Execute(null);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    internal bool CloseMobileTools()
    {
        if (SurveyPicker.IsVisible) { FinishPositionChoice(false); return true; }
        if (_bound is { FieldMode: true } vm) { vm.FieldCommand.Execute(null); return true; }
        if (ShowTools.IsChecked != true) return false;
        ShowTools.IsChecked = false;
        return true;
    }

    private void ShowContextMenu(double lat, double lon)
    {
        if (SurveyPicker.IsVisible || DataContext is not MapViewModel vm) return;
        var coords = string.Create(CultureInfo.InvariantCulture, $"{lat:0.000000}, {lon:0.000000}");
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                new MenuItem { Header = coords, IsEnabled = false },
                new Separator(),
                new MenuItem { Header = L.T("Line of sight from my radio to here"), Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => vm.LineOfSightTo(lat, lon)) },
                new MenuItem { Header = L.T("Set my radio's location here…"), Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => vm.SetRadioLocation(lat, lon)) },
                new MenuItem { Header = L.T("Drop a pin here"), Command = new CommunityToolkit.Mvvm.Input.RelayCommand(() => vm.CenterOn(lat, lon, vm.Zoom, L.T("Dropped pin"))) },
                new MenuItem { Header = L.T("Copy coordinates"), Command = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(() => AppHost.Dialogs.CopyToClipboard(coords)) },
            },
        };
        menu.Open(Map);
    }
}
