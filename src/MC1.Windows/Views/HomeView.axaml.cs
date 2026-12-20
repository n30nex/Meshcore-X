using Avalonia;
using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, e) => LayoutCards(e.NewSize.Width < 720);
    }

    private void LayoutCards(bool narrow)
    {
        if (narrow == (Activity.ColumnDefinitions.Count == 1)) return;
        Cards.Classes.Set("phone", narrow);
        Cards.Margin = narrow ? new Thickness(8, 3, 8, 8) : new Thickness(18, 8, 18, 16);
        Cards.Spacing = narrow ? 8 : 12;
        Heading.IsVisible = !narrow;
        RadioCard.Padding = narrow ? new Thickness(9, 6) : new Thickness(14, 10);
        RadioIcon.Width = RadioIcon.Height = narrow ? 32 : 38;
        RadioLayout.ColumnSpacing = narrow ? 8 : 12;
        RadioLayout.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(Battery, narrow ? 1 : 2);
        Grid.SetRow(Battery, narrow ? 1 : 0);
        foreach (var child in RadioLayout.Children)
            if (child == RadioIcon || child is Button) Grid.SetRowSpan(child, narrow ? 2 : 1);

        Metrics.ColumnDefinitions = new ColumnDefinitions(narrow ? "*,*,*,*" : "Auto,*,*,*,*");
        Metrics.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumnSpan(Period, narrow ? 4 : 1);
        Period.Margin = narrow ? new Thickness(2, 0, 0, 6) : new Thickness(2, 0, 10, 0);
        for (var i = 1; i < Metrics.Children.Count; i++)
        {
            Grid.SetColumn(Metrics.Children[i], narrow ? i - 1 : i);
            Grid.SetRow(Metrics.Children[i], narrow ? 1 : 0);
        }
        Activity.RowSpacing = narrow ? 8 : 12;
        Activity.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
        Activity.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto,Auto,Auto" : "Auto,Auto");
        for (var i = 0; i < Activity.Children.Count; i++)
        {
            Grid.SetRow(Activity.Children[i], narrow ? i : i / 2);
            Grid.SetColumn(Activity.Children[i], narrow ? 0 : i % 2);
        }
    }
}
