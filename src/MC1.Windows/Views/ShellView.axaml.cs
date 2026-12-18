using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ShellView : UserControl
{
    public ShellView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            Browse.IsVisible = e.NewSize.Width >= 800;
            LinkButton.IsVisible = e.NewSize.Height >= 620;
            SyncLabel.IsVisible = e.NewSize.Width >= 820;
        };
        SearchLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !SearchLayer.IsVisible) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Query.IsEffectivelyVisible) Query.Focus(); });
        };
    }

    private void DismissSearch(object? sender, PointerPressedEventArgs e)
    {
        (DataContext as MainWindowViewModel)?.Search.Close();
        e.Handled = true;
    }

    private void OpenMatch(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: WorkspaceResult row } && DataContext is MainWindowViewModel vm)
            vm.Search.Choose(row);
        e.Handled = true;
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.Up) || Matches.ItemCount == 0) return;
        Matches.SelectedIndex = Math.Clamp(Matches.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Matches.ItemCount - 1);
        e.Handled = true;
    }

    private void Toast_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ToastItem t } && DataContext is MainWindowViewModel vm)
        {
            t.Activate();
            vm.Toasts.Remove(t);
        }
    }
}
