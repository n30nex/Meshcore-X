using Avalonia.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views.Mobile;

public partial class Connect : UserControl
{
    public Connect()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            RecentPanel.MaxHeight = e.NewSize.Height < 380 ? 0 : e.NewSize.Height * .25;
            Browse.IsVisible = e.NewSize.Height > 410;
            EmptyHint.IsVisible = e.NewSize.Height > 360;
        };
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is ConnectViewModel vm) vm.StopScanCommand.Execute(null);
        base.OnDetachedFromVisualTree(e);
    }
}
