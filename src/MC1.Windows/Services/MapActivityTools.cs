using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

namespace MC1.Windows.Services;

public static class MapActivityTools
{
    public static async Task ShowAsync(bool antenna)
    {
        if (AppHost.Core.RadioId is not { } radio)
        {
            await AppHost.Dialogs.ShowInfo("Local RX history", "Select a saved radio first.");
            return;
        }
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            var window = new MapActivityWindow(radio, antenna) { Icon = owner.Icon };
            if (owner.Screens.ScreenFromWindow(owner) is { } screen)
            {
                window.Width = Math.Min(window.Width, screen.WorkingArea.Width / screen.Scaling - 32);
                window.Height = Math.Min(window.Height, screen.WorkingArea.Height / screen.Scaling - 60);
            }
            await window.ShowDialog(owner);
        }
    }
}
