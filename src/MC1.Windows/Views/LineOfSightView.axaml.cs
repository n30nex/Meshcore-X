using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class LineOfSightView : UserControl
{
    public LineOfSightView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (this.FindAncestorOfType<MobileShell>() == null) return;
            Endpoints.ColumnDefinitions = new ColumnDefinitions("*");
            Endpoints.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            for (var i = 0; i < Endpoints.Children.Count; i++)
            {
                Grid.SetColumn(Endpoints.Children[i], 0);
                Grid.SetRow(Endpoints.Children[i], i);
            }
            Swap.HorizontalAlignment = HorizontalAlignment.Center;
            if (Swap.Content is PathIcon icon) icon.RenderTransform = null;
            LossTable.ColumnDefinitions = new ColumnDefinitions("*,*");
        };
    }
}
