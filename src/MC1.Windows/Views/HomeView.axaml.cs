using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            if (this.FindAncestorOfType<MobileShell>() == null) return;
            var narrow = e.NewSize.Width < 620;
            if (narrow == (Activity.ColumnDefinitions.Count == 1)) return;
            Cards.Margin = narrow ? new Thickness(10, 6) : new Thickness(18, 8, 18, 16);
            Heading.IsVisible = RadioIcon.IsVisible = !narrow;
            Metrics.ColumnSpacing = narrow ? 6 : 12;
            foreach (var card in Metrics.Children.OfType<Border>())
                card.Padding = narrow ? new Thickness(8, 10) : new Thickness(16, 13);
            Activity.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
            Activity.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto,Auto,Auto" : "Auto,Auto");
            for (var i = 0; i < Activity.Children.Count; ++i)
            {
                Grid.SetRow(Activity.Children[i], narrow ? i : i / 2);
                Grid.SetColumn(Activity.Children[i], narrow ? 0 : i % 2);
            }
        };
    }
}
