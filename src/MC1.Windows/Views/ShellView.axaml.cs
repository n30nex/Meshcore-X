using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ShellView : UserControl
{
    public ShellView()
    {
        InitializeComponent();
        // The second tap on Chats steps back. A first tap from another tab must
        // still return to the same conversation, so capture the selection before it changes.
        (IPointer Pointer, NavItem Tab, bool Reselected)? press = null;
        TabBar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            press = (e.Source as Control)?.DataContext is NavItem item &&
                e.GetCurrentPoint(TabBar).Properties.IsLeftButtonPressed
                ? (e.Pointer, item, item == TabBar.SelectedItem) : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        // A rapid pair of taps can produce DoubleTapped in place of Tapped.
        TabBar.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (press is not { } down || down.Pointer != e.Pointer) return;
            press = null;
            if ((TabBar.InputHitTest(e.GetPosition(TabBar)) as Control)?.DataContext != down.Tab) return;
            if (down.Reselected && down.Tab.Page == Page.Chats)
                this.GetVisualDescendants().OfType<ChatsView>().FirstOrDefault(v => v.IsNarrow)?.BackToList();
            else if (DataContext is MainWindowViewModel main && main.SelectedNav != down.Tab)
                main.Navigate(down.Tab.Page);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        SizeChanged += (_, e) =>
        {
            VersionTag.IsVisible = e.NewSize.Width >= 900;
            SearchHint.IsVisible = e.NewSize.Width >= 800;
            HeaderBattery.IsVisible = e.NewSize.Width >= 840;
            FullName.IsVisible = e.NewSize.Width >= 640;
            ShortName.IsVisible = !FullName.IsVisible;
            StatusCaption.MaxWidth = e.NewSize.Width < 640 ? 92 : 159;
            TabStrip.Classes.Set("short", e.NewSize.Height < 640);
        };
        ConnectionLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (ConnectionLayer.IsVisible) ClosePanel.Focus();
            else if (ConnectionButton.IsEffectivelyVisible) ConnectionButton.Focus();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !ConnectionLayer.IsVisible) return;
            (DataContext as MainWindowViewModel)?.CloseConnection();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SearchLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty || !SearchLayer.IsVisible) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Query.IsEffectivelyVisible) Query.Focus(); });
        };
    }

    private void DismissConnection(object? sender, PointerPressedEventArgs e)
    {
        (DataContext as MainWindowViewModel)?.CloseConnection();
        e.Handled = true;
    }

    private void ConnectionAction(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => (DataContext as MainWindowViewModel)?.CloseConnection();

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
