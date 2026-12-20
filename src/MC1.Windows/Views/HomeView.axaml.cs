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

        Overview.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "1.15*,*");
        Overview.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(ActivityLog, narrow ? 0 : 1);
        Grid.SetRow(ActivityLog, narrow ? 1 : 0);

        Nearby.Spacing = Conversations.Spacing = Activity.RowSpacing = Cards.Spacing;
        Activity.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
        Activity.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(Nearby, narrow ? 0 : 1);
        Grid.SetRow(Nearby, narrow ? 1 : 0);
        // Keep the map just below chats on phones without remounting the map.
        (narrow ? Conversations : Nearby).Children.Remove(RoutesCard);
        (narrow ? Nearby : Conversations).Children.Insert(1, RoutesCard);
        (narrow ? Conversations : Cards).Children.Remove(BeaconCard);
        (narrow ? Cards : Conversations).Children.Add(BeaconCard);
    }
}
