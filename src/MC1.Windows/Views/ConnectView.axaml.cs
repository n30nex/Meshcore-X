using Avalonia.Controls;

namespace MC1.Windows.Views;

public partial class ConnectView : UserControl
{
    public ConnectView() => InitializeComponent();

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is ViewModels.ConnectViewModel vm) vm.StopScanCommand.Execute(null);
        base.OnDetachedFromVisualTree(e);
    }
}
