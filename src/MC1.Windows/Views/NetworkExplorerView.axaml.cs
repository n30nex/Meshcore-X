using Avalonia;
using Avalonia.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class NetworkExplorerView : UserControl
{
    public NetworkExplorerView()
    {
        InitializeComponent();
        Workspace.SizeChanged += (_, _) => ArrangePanels();
        MapPanel.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) ArrangePanels();
        };
        Map.SizeChanged += (_, e) =>
        {
            if (DataContext is NetworkExplorerViewModel vm) vm.Resize(e.NewSize.Width, e.NewSize.Height);
        };
        Entries.PropertyChanged += (_, e) =>
        {
            if (e.Property != ItemsControl.ItemsSourceProperty) return;
            Summary.Offset = default;
            if (Entries.ItemCount > 0) Entries.ScrollIntoView(0);
        };
    }

    private void ArrangePanels()
    {
        var wide = Workspace.Bounds.Width >= 760 && MapPanel.IsVisible;
        var mapHeight = !wide && MapPanel.IsVisible && Workspace.Bounds.Height > 270
            ? Math.Min(290, Workspace.Bounds.Height * .40) : 0;
        Workspace.ColumnDefinitions[1].Width = wide ? new GridLength(380) : new GridLength(0);
        Workspace.RowDefinitions[0].Height = new GridLength(mapHeight);
        Grid.SetRow(MapPanel, wide ? 1 : 0);
        Grid.SetColumn(Details, wide ? 1 : 0);
        Details.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 4, 0, 0);
        Summary.MaxHeight = Math.Max(64, (Workspace.Bounds.Height - mapHeight) * .6);
    }
}
