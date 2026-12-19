using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class MessageReceptionView : UserControl
{
    public MessageReceptionView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => DetailsScroll.ScrollToHome();
        SizeChanged += (_, e) => Excerpt.IsVisible = e.NewSize.Height >= 340;
    }
}
