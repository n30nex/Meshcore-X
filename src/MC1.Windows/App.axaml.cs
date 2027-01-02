using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

namespace MC1.Windows;

public partial class App : Application
{
    internal SettingsStore? StartupSettings { get; init; }
    private MainWindow? _window = null;
    private MeshApp? _core;
    private bool _quitting;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime mobile)
            InitializeMobile(mobile);
#if !XCAN_ANDROID_SHARED
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
#if XCAN_PATCH_PREVIEW
            Name = MC1.Core.Services.XcanBuild.Title;
#elif XCAN_UPDATER_PREVIEW
            Name = "MeshCore-XCAN Updater Preview";
#elif XCAN_UI_PREVIEW
            Name = "MeshCore-XCAN UI Preview 8";
#elif XCAN_CARTO_PREVIEW
            Name = "MeshCore-XCAN 1.6.5 Preview 2";
#elif XCAN_16_PREVIEW
            Name = "MeshCore-XCAN 1.6 Preview 3";
#elif XCAN_15_PREVIEW
            Name = "MeshCore-XCAN 1.5 Preview 3";
#elif XCAN_MAP_LAB
            Name = "MeshCore-XCAN · Map Lab (test)";
#elif XCAN_WORKSPACE_PREVIEW
            Name = "MeshCore-XCAN · Workspace Preview";
#elif XCAN_PERFORMANCE_PREVIEW
            Name = "MeshCore-XCAN 1.11.1 Performance Preview 8";
#endif
            _core = new MeshApp(startupSettings: StartupSettings);
            if (UnixPasswordProtection.IsAvailable)
                _core.Secrets.UseProtection(new UnixPasswordProtection(AppPaths.Root));
            AppHost.Core = _core;
            _core.Log.DebugEnabled = _core.Settings.Current.DebugLogging;
            _core.Log.PruneOldFiles();
            _core.Log.Info("App", $"MeshCore-XCAN {typeof(App).Assembly.GetName().Version} starting ({System.Runtime.InteropServices.RuntimeInformation.OSDescription}, {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})");
            AppHost.ApplyTheme = ApplyTheme;
            Appearance.Initialize(_core.Settings.Current);
            WorkspaceAccent.Attach(_core.Settings);
            L.SetLanguage(L.Resolve(_core.Settings.Current.Language));
            _core.Log.Info("App", $"Language: {L.Code} (system: {L.SystemUiCulture.Name})");
            AppHost.ChangeLanguage = ChangeLanguage;
            LocalizeTray();

            var dialogs = new DialogService();
            AppHost.Dialogs = dialogs;
            _core.Notifier = new InAppNotifier();
#if WINDOWS
            Platform.Windows.WindowsPlatform.Initialize(_core);
#else
            Platform.Unix.UnixBluetooth.Initialize(_core);
#endif
            // A zero unread count won't fire UnreadChanged. Show the correct profile title immediately.
            _window = new MainWindow { Title = Name };
            _window.RestorePlacement();
            dialogs.Owner = _window;
            desktop.MainWindow = _window;
            AppHost.ActivateWindow = ActivateMainWindow;
            AppHost.PlayStartupAnimation = Replay;
            Appearance.ReplayRequested += Replay;
            _window.Closed += (_, _) => Appearance.ReplayRequested -= Replay;
            void Replay() => _window?.ShowStartupSplash();
            AppHost.ShowOverlay = (content, width) => _window?.ShowOverlayAsync(content, width) ?? Task.CompletedTask;
            SingleInstance.ActivationRequested += args => Dispatcher.UIThread.Post(() =>
            {
                ActivateMainWindow();
                if (args.FirstOrDefault(a => a.StartsWith("meshcore://", StringComparison.OrdinalIgnoreCase)) is { } url && AppHost.Main is { } main)
                    _ = DeepLinks.HandleAsync(url, main);
            });
            SingleInstance.Listen();
            _window.Closing += OnWindowClosing;
            AppHost.UnreadChanged = UnreadBadge.Update;
            _window.Activated += (_, _) =>
            {
                _core.Messages.AppIsForeground = true;
                AppHost.Main?.OnWindowActivated();
            };
            _window.Deactivated += (_, _) =>
            {
                _core.Messages.AppIsForeground = _window.WindowState != WindowState.Minimized && _window.IsVisible && _window.IsActive;
                if (!_core.Messages.AppIsForeground) AppHost.Main?.Home.RememberAway();
                AppHost.Main?.Search.Close();
            };
            desktop.ShutdownRequested += (_, _) => { AppHost.Main?.Home.RememberAway(); _window.SavePlacement(); _core.FlushLastConversation(); _quitting = true; };
            // Started by Windows at sign-in: stay in the notification area unless the user wants the window.
            var autoStarted = OperatingSystem.IsWindows() && desktop.Args?.Contains("--autostart", StringComparer.OrdinalIgnoreCase) == true;
            if (autoStarted && _core.Settings.Current.StartMinimized)
            {
                _core.Messages.AppIsForeground = false;
                _core.Log.Info("App", "Started with Windows (in the notification area)");
            }
            var showWindow = !(autoStarted && _core.Settings.Current.StartMinimized);
            var link = desktop.Args?.FirstOrDefault(a => a.StartsWith("meshcore://", StringComparison.OrdinalIgnoreCase));
            if (showWindow)
            {
                if (link is null && Appearance.StartupEnabled)
                    _window.ShowStartupSplash();
                _window.Show();
            }

            // Connect immediately, even if the launch overlay hasn't painted its first frame.
            var started = System.Diagnostics.Stopwatch.StartNew();
            var vm = new MainWindowViewModel();
            AppHost.Main = vm;
            _window.DataContext = vm;
            _ = vm.AutoConnectOnLaunch();
            // Launching into the tray skips onboarding. Keep long-running companions current too.
            var checks = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            void CheckUpdates()
            {
                if (!_quitting && AppHost.Main is { } main) _ = main.Settings.RefreshReleaseAsync(automatic: true);
            }
            checks.Tick += (_, _) => CheckUpdates();
            checks.Start();
            desktop.Exit += (_, _) => checks.Stop();
            Dispatcher.UIThread.Post(CheckUpdates, DispatcherPriority.Background);
            if (link is not null) Dispatcher.UIThread.Post(() => _ = DeepLinks.HandleAsync(link, vm), DispatcherPriority.Background);
            if (showWindow)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _core.Log.Info("App", $"Ready in {started.ElapsedMilliseconds} ms");
                    if (desktop.Args?.Contains("--update-failed") == true)
                        _ = dialogs.ShowError("Update didn’t finish", "XCAN is still using the previous version. Open Settings → About to try again or download the ZIP from release notes.");
                    else _ = AppHost.Main?.StartFirstRunAsync();
                }, DispatcherPriority.Background);
            }
        }
#endif
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Switches the language (a code, or null for Windows' language) and rebuilds the whole UI in it: new view-models
    /// and views, on the same page; the radio connection and everything in the core carry on untouched.
    /// </summary>
    private void ChangeLanguage(string? setting)
    {
        if (_window?.SwitchLanguage(setting) == true) LocalizeTray();
    }

    private readonly Dictionary<NativeMenuItem, string> _trayEnglish = [];

    /// <summary>The tray icon's menu in the app's language (it's made once, with the English in App.axaml).</summary>
    private void LocalizeTray()
    {
        foreach (var icon in TrayIcon.GetIcons(this) ?? [])
        {
            if (!OperatingSystem.IsWindows())
            {
                icon.IsVisible = false;
                continue;
            }
            icon.ToolTipText = Name;
            if (icon.Menu is null) continue;
            foreach (var item in icon.Menu.Items.OfType<NativeMenuItem>())
            {
                if (!_trayEnglish.TryGetValue(item, out var english)) _trayEnglish[item] = english = item.Header ?? "";
                item.Header = L.T(english);
            }
        }
    }

    private void ApplyTheme(string theme)
    {
        RequestedThemeVariant = Appearance.Variant(theme, DateTime.Now);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_quitting || _core is null) return;
        // Some Linux desktops have no tray. Never hide the only window on close there or on macOS.
        if (OperatingSystem.IsWindows() && _core.Settings.Current.MinimizeToTray)
        {
            e.Cancel = true;
            _window?.Hide();
            _core.Messages.AppIsForeground = false;
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _core.Notifier.ShowInfo(L.T("MeshCore is still running"), L.T("It stays connected in the notification area. Right-click the tray icon to quit."));
            }
            return;
        }
        e.Cancel = true;
        _ = QuitAsync();
    }

    private bool _trayHintShown;

    public void ActivateMainWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        _window.Topmost = true;
        _window.Topmost = false;
        if (_core is not null) _core.Messages.AppIsForeground = true;
    }

#if !XCAN_FDROID
    // Only a confirmed in-app action can queue a replacement. No package paths are accepted on the command line.
    internal static (string Path, ReleasePackage Package)? PendingUpdate { get; private set; }

    internal async Task RestartForUpdateAsync(string path, ReleasePackage package)
    {
        if (_quitting || !WindowsPackageUpdate.IsSupported || ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime)
            return;
        AppHost.Main?.Chats.Active?.Deactivate();
        PendingUpdate = (path, package);
        await QuitAsync();
    }
#endif

    private async Task QuitAsync()
    {
        AppHost.Main?.Home.RememberAway();
        if (_quitting) return;
        _quitting = true;
#if !XCAN_FDROID
        AppHost.Main?.Settings.CancelUpdate();
#endif
        try
        {
            _window?.SavePlacement();
            if (_core is not null)
            {
                var dispose = _core.DisposeAsync().AsTask();
                await Task.WhenAny(dispose, Task.Delay(3000));
            }
        }
        catch { /* shutting down anyway */ }
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    private void TrayIcon_OnClicked(object? sender, EventArgs e) => ActivateMainWindow();
    private void TrayOpen_OnClick(object? sender, EventArgs e) => ActivateMainWindow();
    private void TrayQuit_OnClick(object? sender, EventArgs e) => _ = QuitAsync();
}
