using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class MessageReceptionView : UserControl
{
    public MessageReceptionView()
    {
        InitializeComponent();
        // A stacked inspector can be only a few lines high. Start with the selected
        // tab and leave the packet summary and actions reachable below its rows.
        SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Height < 340;
            if (compact == (Grid.GetRow(Pages) == 0)) return;
            Grid.SetRow(Pages, compact ? 0 : 3);
            Grid.SetRow(Summary, compact ? 3 : 0);
            PathHint.IsVisible = !compact;
            DetailsScroll.ScrollToHome();
        };
    }
}
