using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class CartoMiniView : UserControl
{
    public CartoMiniView() => InitializeComponent();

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
