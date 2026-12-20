using Avalonia.Controls;

namespace MC1.Windows.Views.Mobile;

public partial class RegionPicker : UserControl
{
    public RegionPicker()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            Banner.IsVisible = e.NewSize.Height >= 590;
            Heading.IsVisible = e.NewSize.Height >= 360;
            Suggestion.IsVisible = e.NewSize.Height >= 470;
        };
    }
}
