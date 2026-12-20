using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using MC1.Windows.Services;

namespace MC1.Windows.Views;

public partial class PathInspectorView : UserControl
{
    public PathInspectorView() => InitializeComponent();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!OperatingSystem.IsAndroid() && this.FindAncestorOfType<MobileDialogs>() is null) return;

        // The phone dialog already provides the title. Keep both sections in a
        // single vertical scroll so the terrain panel cannot end up offscreen.
        InspectorLayout.Classes.Set("phoneTerrain", true);
        InspectorLayout.Margin = new Thickness(10, 0, 10, 8);
        InspectorLayout.RowSpacing = 6;
        InspectorTitle.IsVisible = false;
        InspectorScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        PathSections.MinWidth = 0;
        PathSections.ColumnDefinitions = new ColumnDefinitions("*");
        PathSections.RowDefinitions = new RowDefinitions("Auto,Auto");
        PathSections.RowSpacing = 6;
        Grid.SetColumn(TerrainSection, 0);
        Grid.SetRow(TerrainSection, 1);

        TerrainInputs.ColumnDefinitions = new ColumnDefinitions("*,*");
        TerrainInputs.RowDefinitions = new RowDefinitions("Auto,Auto");
        TerrainInputs.RowSpacing = 6;
        Grid.SetColumn(FrequencyInput, 0);
        Grid.SetColumnSpan(FrequencyInput, 2);
        Grid.SetRow(FrequencyInput, 1);
    }
}
