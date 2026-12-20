using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class TracePathView : UserControl
{
    public TracePathView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (this.FindAncestorOfType<MobileShell>() == null) return;
            TraceLayout.ColumnDefinitions = new ColumnDefinitions("*");
            TraceLayout.RowDefinitions = new RowDefinitions("268,Auto");
            Grid.SetColumn(PathScroller, 0);
            Grid.SetRow(PathScroller, 1);
            PathScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            TraceOptions.Margin = new Thickness(12);
        };
    }
}
