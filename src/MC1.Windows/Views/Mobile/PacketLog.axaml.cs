using Avalonia.Controls;
using Avalonia.Interactivity;

namespace MC1.Windows.Views.Mobile;

public partial class PacketLog : UserControl
{
    public PacketLog() => InitializeComponent();

    private void Back(object? sender, RoutedEventArgs e) => Packets.SelectedItem = null;
}
