using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Windows.Services;

namespace MC1.Windows.Views;

public partial class MessageDetailsView : UserControl
{
    public MessageDetailsView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (!OperatingSystem.IsAndroid() && this.FindAncestorOfType<MobileDialogs>() is null) return;
            Details.Margin = new Thickness(10, 4, 10, 12);
            Details.Classes.Add("phoneDetails");
        };
    }

    private void FitDetailRow(object? sender, RoutedEventArgs e)
    {
        if (sender is not Grid row || !Details.Classes.Contains("phoneDetails")) return;
        row.ColumnDefinitions = new ColumnDefinitions("2*,3*");
        row.ColumnSpacing = 8;
        row.MinHeight = 40;
    }
}
