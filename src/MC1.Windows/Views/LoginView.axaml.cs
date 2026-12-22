using Avalonia.Controls;
using Avalonia.Threading;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class LoginView : UserControl
{
    public LoginView()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => PasswordBox.Focus(), DispatcherPriority.Background);
        // Also covers Escape, the window close button and Android Back.
        DetachedFromVisualTree += (_, _) => (DataContext as LoginViewModel)?.CancelPendingLogin();
    }

    private void Cancel_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not LoginViewModel vm) return;
        vm.CancelPendingLogin();
        vm.Close?.Invoke();
    }
}
