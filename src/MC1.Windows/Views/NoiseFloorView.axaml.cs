using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class NoiseFloorView : UserControl
{
    public NoiseFloorView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (this.FindAncestorOfType<MobileShell>() != null) Readings.Columns = 2;
        };
    }
}
