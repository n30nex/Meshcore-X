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
            RadioIcon.IsVisible = false;
            ActivePreset.Margin = RepeatHint.Margin = new Thickness(0, 0, 0, 6);
            Recommendation.ColumnDefinitions[0].Width = new GridLength(0);

            // Give text fields the full row below their label. Leave switches beside their text.
            foreach (var row in this.GetLogicalDescendants().OfType<Grid>().Where(g => g.Classes.Contains("setting")))
            {
                if (row.Children.FirstOrDefault() is not TextBlock label || !label.Classes.Contains("label")) continue;
                row.RowSpacing = 4;
                row.Margin = new Thickness(0, 6);
                row.RowDefinitions = new RowDefinitions("Auto,Auto");
                row.ColumnDefinitions[0].Width = new GridLength(0);
                Grid.SetColumnSpan(label, row.ColumnDefinitions.Count);
                foreach (var field in row.Children.Skip(1)) Grid.SetRow(field, 1);
            }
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
