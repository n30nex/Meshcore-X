using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.Services;

namespace MC1.Windows.Views;

public partial class NewChatView : UserControl
{
    public NewChatView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            if (!OperatingSystem.IsAndroid() && this.FindAncestorOfType<MobileDialogs>() is null) return;
            Pages.Margin = new Thickness(8, 2);
            Pages.Classes.Set("phoneChat", true);
        };
    }
}
