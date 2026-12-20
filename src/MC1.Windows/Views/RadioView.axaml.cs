using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class RadioView : UserControl
{
    public RadioView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (this.FindAncestorOfType<MobileShell>() == null) return;
            RadioPage.Classes.Set("phone", true);
            RadioPage.Margin = new Thickness(12, 6, 12, 20);
            RadioPage.Spacing = 3;
            PageTitle.FontSize = 20;
            PageTitle.Margin = new Thickness(4, 0, 0, 4);
            DeviceTitle.FontSize = 18;
            DeviceCard.Padding = new Thickness(12, 9);
            DeviceMetrics.Spacing = 2;
            RadioIcon.IsVisible = false;
            // Keep the device name and model above the live stats, even on narrow phones.
            DeviceHeader.ColumnDefinitions = new ColumnDefinitions("*");
            DeviceHeader.RowDefinitions = new RowDefinitions("Auto,Auto");
            DeviceHeader.RowSpacing = 6;
            Grid.SetColumn(DeviceSummary, 0);
            DeviceSummary.Margin = default;
            Grid.SetColumn(DeviceStatus, 0);
            Grid.SetRow(DeviceStatus, 1);
            DeviceStatus.ColumnDefinitions = new ColumnDefinitions("*,Auto");
            DeviceStatus.ColumnSpacing = 8;
            DeviceStatus.RowDefinitions = new RowDefinitions("Auto");
            Grid.SetRow(DeviceActions, 0);
            Grid.SetColumn(DeviceActions, 1);
            foreach (var metric in DeviceMetrics.Children.OfType<TextBlock>())
            {
                metric.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
                metric.TextWrapping = Avalonia.Media.TextWrapping.Wrap;
            }
            KnownRadiosTitle.Text = "SAVED RADIOS";
            SyncClockButton.Content = "Sync clock to phone";
            NewVariable.ColumnDefinitions = new ColumnDefinitions("*,*,Auto");
            ActivePreset.Margin = RepeatHint.Margin = new Thickness(0, 0, 0, 6);
            Recommendation.ColumnDefinitions[0].Width = new GridLength(0);

            // Give text fields the full row below their label. Leave switches beside their text.
            foreach (var row in this.GetLogicalDescendants().OfType<Grid>().Where(g => g.Classes.Contains("setting")))
            {
                if (row.Children.FirstOrDefault() is not TextBlock label || !label.Classes.Contains("label")) continue;
                row.RowSpacing = 3;
                row.Margin = new Thickness(0, 3);
                row.RowDefinitions = new RowDefinitions("Auto,Auto");
                row.ColumnDefinitions[0].Width = new GridLength(0);
                Grid.SetColumnSpan(label, row.ColumnDefinitions.Count);
                foreach (var field in row.Children.Skip(1)) Grid.SetRow(field, 1);
            }
            // Longitude needs more space than half of a phone row alongside Apply.
            Coordinates.ColumnDefinitions = new ColumnDefinitions("*,Auto");
            Coordinates.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            Grid.SetColumnSpan(Coordinates.Children[0], 2);
            for (int i = 1; i <= 2; i++)
            {
                Grid.SetColumn(Coordinates.Children[i], 0);
                Grid.SetRow(Coordinates.Children[i], i);
                Coordinates.Children[i].Margin = default;
            }
            Grid.SetColumn(Coordinates.Children[3], 1);
            Grid.SetRowSpan(Coordinates.Children[3], 2);
            AreaFields.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
            AreaFields.ColumnDefinitions = new ColumnDefinitions("*");
            for (var i = 0; i < AreaFields.Children.Count; i++)
            {
                var item = AreaFields.Children[i];
                Grid.SetColumn(item, 0);
                Grid.SetColumnSpan(item, 1);
                Grid.SetRow(item, i);
            }
        };
    }
}
