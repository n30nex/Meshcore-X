using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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
            Cards.Classes.Set("phone", narrow);
            Cards.Margin = narrow ? new Thickness(8, 3, 8, 8) : new Thickness(18, 8, 18, 16);
            Cards.Spacing = narrow ? 7 : 12;
            Heading.IsVisible = !narrow;
            RadioCard.Padding = narrow ? new Thickness(9, 6) : new Thickness(16, 14);
            RadioIcon.Width = RadioIcon.Height = narrow ? 32 : 44;
            SummaryTitle.FontSize = narrow ? 16 : 18;
            Activity.RowSpacing = narrow ? 7 : 12;
            RadioLayout.ColumnSpacing = narrow ? 8 : 12;
            RadioLayout.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
            Grid.SetColumn(Battery, narrow ? 1 : 2);
            Grid.SetRow(Battery, narrow ? 1 : 0);
            foreach (var child in RadioLayout.Children)
                if (child == RadioIcon || child is Button) Grid.SetRowSpan(child, narrow ? 2 : 1);

            // A timestamp should never split between the time and its AM/PM marker.
            Summary.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "Auto,*");
            Summary.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
            Grid.SetColumn(Updated, narrow ? 0 : 1);
            Grid.SetRow(Updated, narrow ? 1 : 0);
            Updated.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Updated.Margin = narrow ? new Thickness(4, 2, 0, 0) : default;
            Metrics.Classes.Set("phone", narrow);
            HeardLabel.Text = narrow ? L.T("Repeaters") : "Repeaters heard";
            ReceivedLabel.Text = narrow ? L.T("Received") : "Messages received";
            SentLabel.Text = narrow ? L.T("Sent") : "Messages sent";
            Metrics.ColumnSpacing = narrow ? 6 : 12;
            foreach (var card in Metrics.Children.OfType<Border>())
                card.Padding = narrow ? new Thickness(8, 7) : new Thickness(16, 13);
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
