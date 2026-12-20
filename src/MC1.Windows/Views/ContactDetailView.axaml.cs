using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace MC1.Windows.Views;

public partial class ContactDetailView : UserControl
{
    public ContactDetailView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (!OperatingSystem.IsAndroid() && this.FindAncestorOfType<MobileShell>() is null) return;
            ProfileHeader.Margin = new Thickness(2, 0);
            ContactName.FontSize = 23;
            ContactName.MaxLines = 2;
            ContactName.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
            History.Padding = new Thickness(12, 6, 12, 12);
            ProfileActions.Margin = new Thickness(0, 8, -8, 0);
            ProfileActions.SizeChanged -= FitActions;
            ProfileActions.SizeChanged += FitActions;
        };
    }

    private void FitActions(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0) return;
        var columns = e.NewSize.Width >= 540 ? 5 : e.NewSize.Width >= 392 ? 4 : 3;
        // WrapPanel.ItemWidth also reserves empty slots for hidden actions.
        var cell = Math.Floor(e.NewSize.Width / columns);
        foreach (var child in ProfileActions.Children)
            child.Width = Math.Max(60, cell - child.Margin.Left - child.Margin.Right);
    }
}
