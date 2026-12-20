using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class ToolsView : UserControl
{
    public ToolsView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 780;
            if (ToolPicker.IsVisible == narrow) return;
            ToolPicker.IsVisible = narrow;
            ToolList.IsVisible = !narrow;
            Layout.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 222);
        };
    }
}
