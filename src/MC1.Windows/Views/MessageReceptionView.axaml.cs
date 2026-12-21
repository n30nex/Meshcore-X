using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class MessageReceptionView : UserControl
{
    public MessageReceptionView()
    {
        InitializeComponent();
        DetailsScroll.ScrollChanged += (_, _) =>
        {
            if (DataContext is MessageReceptionViewModel vm) vm.ScrollOffset = DetailsScroll.Offset.Y;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not MessageReceptionViewModel vm || vm.ScrollOffset <= 0)
            {
                DetailsScroll.ScrollToHome();
                return;
            }
            // The view locator may create a new inspector. Wait for its content
            // extent before restoring, so the scroll viewer doesn't clamp to zero.
            var offset = vm.ScrollOffset;
            Dispatcher.UIThread.Post(() =>
            {
                if (DataContext == vm) DetailsScroll.Offset = new Vector(0, offset);
            }, DispatcherPriority.Loaded);
        };
        SizeChanged += (_, e) => Excerpt.IsVisible = e.NewSize.Height >= 340;
    }

    private async void OpenReplay(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MessageReceptionViewModel vm)
            await ShellView.ShowReplayAsync(this, vm.CreateReplay());
    }

    private void OnArrivalClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ReceptionRow row, Parent: StackPanel entry }) return;
        // Reveal the opened route, keeping the selected row visible for a long path.
        Dispatcher.UIThread.Post(() =>
        {
            if (entry.DataContext != row || DataContext is not MessageReceptionViewModel vm || vm.Selected != row) return;
            var height = Math.Min(entry.Bounds.Height, DetailsScroll.Viewport.Height);
            entry.BringIntoView(new Rect(0, 0, entry.Bounds.Width, height));
        }, DispatcherPriority.Loaded);
    }
}
