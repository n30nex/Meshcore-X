using Avalonia.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class RegionalMapView : UserControl
{
    public RegionalMapView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RegionalMapViewModel vm)
            vm.ViewportSize = () => (Map.Bounds.Width, Map.Bounds.Height);
    }
}
