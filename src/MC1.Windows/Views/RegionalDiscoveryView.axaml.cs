using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class RegionalDiscoveryView : UserControl
{
    public RegionalDiscoveryView()
    {
        InitializeComponent();
        SectionList.SelectionChanged += (_, _) => Results.ScrollToHome();
        SearchInput.TextChanged += (_, _) => Results.ScrollToHome();
    }
}
