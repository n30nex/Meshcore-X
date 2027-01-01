using Avalonia;
using Avalonia.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class SstvView : UserControl
{
    private bool _wide;
    public SstvView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            bool wide = e.NewSize.Width >= 740;
            if (_wide == wide) return;
            _wide = wide;
            Workbench.ColumnDefinitions = new ColumnDefinitions(wide ? "*,*" : "*");
            Grid.SetColumn(Composer, wide ? 1 : 0);
            Grid.SetRow(Composer, wide ? 0 : 1);
            Composer.Margin = wide ? new Thickness(12, 0, 0, 0) : new Thickness(0, 12, 0, 0);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (DataContext is SstvViewModel model) model.OnHidden();
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (DataContext is SstvViewModel model) model.OnShown();
        };
    }
}
