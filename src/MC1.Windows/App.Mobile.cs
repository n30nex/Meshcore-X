using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

namespace MC1.Windows;

public partial class App
{
    // The platform registers the Android radio implementation before Avalonia starts.
    public static Action<MeshApp>? ConfigureMobile { get; set; }
    private MobileShell? _phone;
    private MobileDialogs? _dialogs;

    private void InitializeMobile(ISingleViewApplicationLifetime lifetime)
    {
        _core = new MeshApp();
        AppHost.Core = _core;
        _core.Log.DebugEnabled = _core.Settings.Current.DebugLogging;
        _core.Log.PruneOldFiles();
        AppHost.ApplyTheme = ApplyTheme;
        ApplyTheme(_core.Settings.Current.Theme);
        WorkspaceAccent.Attach(_core.Settings);
        L.SetLanguage(L.Resolve(_core.Settings.Current.Language));
        _core.Notifier = new InAppNotifier();
        ConfigureMobile?.Invoke(_core);
        _phone = new MobileShell();
        _dialogs = new MobileDialogs(_phone);
        AppHost.Dialogs = _dialogs;
        AppHost.ChangeLanguage = setting => _phone.SwitchLanguage(setting);
        AppHost.ShowOverlay = _phone.ShowOverlayAsync;
        AppHost.Main = new MainWindowViewModel();
        _phone.DataContext = AppHost.Main;
        _dialogs.AttachedToVisualTree += (_, _) =>
        {
            var top = TopLevel.GetTopLevel(_dialogs);
            if (top == null) return;
            top.BackRequested -= Back;
            top.BackRequested += Back;
        };
        lifetime.MainView = _dialogs;
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var main = AppHost.Main!;
                await main.AutoConnectOnLaunch();
                await main.StartFirstRunAsync();
            }
            catch (Exception ex)
            {
                await _dialogs.ShowError(L.T("Connection problem"), ex.Message);
            }
        }, DispatcherPriority.Loaded);
    }

    private void Back(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = _dialogs?.DismissTop() == true || _phone?.HandleBack() == true;
    }

    public void SetMobileForeground(bool active)
    {
        if (_phone == null || _core == null) return;
        _phone.IsForeground = active;
        _core.Messages.AppIsForeground = active;
        if (active) AppHost.Main?.OnWindowActivated();
        else AppHost.Main?.Search.Close();
    }
}
