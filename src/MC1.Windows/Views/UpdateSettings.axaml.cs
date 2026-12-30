using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MC1.Windows.Views;

public partial class UpdateSettings : UserControl
{
    public UpdateSettings()
    {
#if XCAN_FDROID
        Content = new TextBlock
        {
            Text = "Use F-Droid to check for and install updates.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(14, 12)
        };
#else
        InitializeComponent();
#endif
    }
}
