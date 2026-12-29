using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => ObserveScale(Vm?.Settings);
        Root.SizeChanged += (_, _) => ApplyScale();
        Closed += (_, _) => ObserveScale(null);
        AddHandler(KeyDownEvent, OnGlobalKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DropEvent, OnDrop);
        DragDrop.SetAllowDrop(this, true);
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private SettingsViewModel? _settings;
    private double _appliedScale = 1;

    private void ObserveScale(SettingsViewModel? settings)
    {
        if (_settings != null) _settings.PropertyChanged -= ScaleChanged;
        _settings = settings;
        if (_settings == null) return;
        _settings.PropertyChanged += ScaleChanged;
        ApplyScale();
    }

    private void ScaleChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.InterfaceScale)) ApplyScale();
    }

    private void ApplyScale()
    {
        if (_settings?.InterfaceScale is not { } selected) return;
        // Allow the shell to reflow. Preserve the minimum usable workspace on smaller displays
        // without overwriting the user's preferred zoom or saved window dimensions.
        var size = Root.Bounds;
        var limit = Math.Max(1, Math.Min(size.Width / MinWidth, size.Height / MinHeight));
        var scale = Math.Min(selected.Factor, limit);
        _settings.ScaleHint = scale < selected.Factor
            ? $"Using {scale:P0} to fit this window" : "";
        if (scale == _appliedScale) return;
        _appliedScale = scale;
        WorkspaceScale.LayoutTransform = new Avalonia.Media.ScaleTransform(scale, scale);
    }

    private PixelPoint? _normalPosition;
    private Size _normalSize;
    private bool _wasMaximized;

    internal void RestorePlacement()
    {
        var s = AppHost.Core.Settings.Current;
        // Position is in physical pixels, client size in device-independent pixels.
        if (s.WindowX is int x && s.WindowY is int y &&
            s.WindowWidth >= MinWidth && s.WindowHeight >= MinHeight &&
            Screens.All.FirstOrDefault(screen => screen.WorkingArea.Contains(new PixelPoint(x + 64, y + 16))) is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            Width = Math.Max(MinWidth, Math.Min(s.WindowWidth, area.Width / scale - 16));
            Height = Math.Max(MinHeight, Math.Min(s.WindowHeight, area.Height / scale - 48));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(Math.Clamp(x, area.X, Math.Max(area.X, area.Right - (int)(Width * scale))),
                Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - (int)((Height + 40) * scale))));
            _normalSize = new Size(Width, Height);
            _normalPosition = Position;
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        void Capture()
        {
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            _wasMaximized = WindowState == WindowState.Maximized;
            if (WindowState != WindowState.Normal || ClientSize.Width < MinWidth || ClientSize.Height < MinHeight) return;
            _normalPosition = Position;
            _normalSize = ClientSize;
        }
        Opened += (_, _) => Capture();
        PositionChanged += (_, _) => Capture();
        SizeChanged += (_, _) => Capture();
    }

    internal void SavePlacement()
    {
        if (_normalPosition is null && !_wasMaximized) return;
        try
        {
            AppHost.Core.Settings.Update(s =>
            {
                s.WindowMaximized = _wasMaximized;
                if (_normalPosition is not { } pos) return;
                s.WindowX = pos.X;
                s.WindowY = pos.Y;
                s.WindowWidth = _normalSize.Width;
                s.WindowHeight = _normalSize.Height;
            });
        }
        catch (Exception ex) { AppHost.Core.Log.Warn("Window", ex.Message); }
    }

    private readonly List<ContentControl> _overlayHosts = [];

    /// <summary>
    /// Switches the language (a code, or null for Windows' language) and rebuilds the whole UI in it: new view-models
    /// and views, on the same page; the radio connection and everything in the core carry on untouched. False when
    /// the language stays the same (the choice is still saved).
    /// </summary>
    public bool SwitchLanguage(string? setting)
    {
        var core = AppHost.Core;
        core.Settings.Update(s => s.Language = string.IsNullOrEmpty(setting) ? null : setting);
        var code = L.Resolve(setting);
        if (code == L.Code) return false;
        L.SetLanguage(code);
        core.Log.Info("App", $"Language changed to {code}");
        var page = AppHost.Main?.SelectedNav?.Page ?? Page.Chats;
        AppHost.Main?.Chats.Active?.Deactivate(); // saves the draft; the new chat list reopens it
        ViewModelBase.DetachAll();
        var vm = new MainWindowViewModel();
        AppHost.Main = vm;
        vm.Navigate(page);
        RebuildShell(vm);
        AppHost.UnreadChanged?.Invoke(vm.Chats.TotalUnread);
        return true;
    }

    /// <summary>
    /// Rebuilds everything shown (after the language changed): a new shell for the new view-model, and the open
    /// overlays (the welcome guide) redrawn from their view-models, which carry on where they were.
    /// </summary>
    public void RebuildShell(MainWindowViewModel vm)
    {
        WorkspaceScale.Child = null;
        DataContext = vm;
        WorkspaceScale.Child = new ShellView();
        foreach (var host in _overlayHosts)
        {
            var content = host.Content;
            host.Content = null;
            host.Content = content;
        }
    }

    /// <summary>
    /// Shows a view-model as a card over the window (dimmed behind), until it calls its <c>Close</c> action.
    /// Used for the welcome guide and the radio set-up.
    /// </summary>
    public Task ShowOverlayAsync(object viewModel, double width = 620)
    {
        var done = new TaskCompletionSource();
        if (Content is not Panel root) { done.SetResult(); return done.Task; }
        var host = new ContentControl { Content = viewModel };
        _overlayHosts.Add(host);
        var card = new Border
        {
            MaxWidth = width,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(16),
            Child = new ScrollViewer { Content = host },
            Opacity = 0,
            RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(18px)"),
            Transitions =
            [
                new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220) },
                new Avalonia.Animation.TransformOperationsTransition { Property = RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut() },
            ],
        };
        card.Classes.Add("overlaycard");
        var backdrop = new Border
        {
            Background = new Avalonia.Media.SolidColorBrush(viewModel is RegionPickerViewModel
                ? Avalonia.Media.Color.FromArgb(234, 5, 14, 19)
                : Avalonia.Media.Color.FromArgb(150, 6, 10, 20)),
            ZIndex = 9_000,
            Child = card,
        };
        if (root is Grid grid)
        {
            Grid.SetRowSpan(backdrop, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(backdrop, Math.Max(1, grid.ColumnDefinitions.Count));
        }
        var closeProp = viewModel.GetType().GetProperty("Close");
        if (closeProp?.PropertyType == typeof(Action) && closeProp.CanWrite)
            closeProp.SetValue(viewModel, new Action(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                root.Children.Remove(backdrop);
                _overlayHosts.Remove(host);
                done.TrySetResult();
            })));
        root.Children.Add(backdrop);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            card.Opacity = 1;
            card.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(0px)");
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        return done.Task;
    }

    /// <summary>
    /// Plays the start-up animation over the window, then removes it; returns it (null if it isn't shown). With
    /// <paramref name="autoStart"/> false it shows its dark first frame and waits for <c>Start()</c> (MeshCore builds
    /// its pages behind it first). Refreshes wait while it plays (see <see cref="Debouncer.Hold"/>).
    /// </summary>
    public Controls.StartupSplash? ShowStartupSplash(bool autoStart = true)
    {
        if (Content is not Panel root || root.Children.OfType<Controls.StartupSplash>().Any()) return null;
        var splash = new Controls.StartupSplash { Sound = AppHost.Core?.Settings.Current.StartupSound ?? false };
        if (root is Grid grid)
        {
            Grid.SetRowSpan(splash, Math.Max(1, grid.RowDefinitions.Count));
            Grid.SetColumnSpan(splash, Math.Max(1, grid.ColumnDefinitions.Count));
        }
        splash.ZIndex = 10_000;
        Debouncer.Hold();
        var released = false;
        void Release()
        {
            if (released) return;
            released = true;
            Debouncer.Release();
        }
        splash.Finished += () =>
        {
            root.Children.Remove(splash);
            Release();
        };
        // Never hold refreshes for long, whatever happens to the animation.
        Avalonia.Threading.DispatcherTimer.RunOnce(Release, TimeSpan.FromMilliseconds(Controls.StartupSplash.TotalDuration + 6000));
        root.Children.Add(splash);
        if (autoStart) Avalonia.Threading.Dispatcher.UIThread.Post(splash.Start, Avalonia.Threading.DispatcherPriority.Loaded);
        return splash;
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm || _overlayHosts.Count != 0) return;
        if (WorkspaceScale.Child is ShellView { CartoOpen: true } shell)
        {
            if (e.Key == Key.Escape)
            {
                shell.CartoEscape();
                e.Handled = true;
            }
            return;
        }
        if (vm.ConnectionOpen && (e.Key == Key.Escape || (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))))
        {
            vm.CloseConnection();
            if (e.Key == Key.Escape) { e.Handled = true; return; }
        }
        if (vm.Search.IsOpen)
        {
            if (e.Key == Key.Escape) { vm.Search.Close(); e.Handled = true; }
            if (e.Key == Key.Enter) { vm.Search.Choose(vm.Search.Selected); e.Handled = true; }
            return;
        }
        if (e.Key == Key.Escape && vm.SelectedNav.Page == Page.Tools &&
            vm.Tools.Current == vm.Tools.Network && vm.Tools.Network.TryBack())
        {
            e.Handled = true;
            return;
        }
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (e.Key == Key.K) { vm.Search.Show(); e.Handled = true; return; }
        Page? page = e.Key switch
        {
            Key.D0 => Page.Home,
            Key.D1 => Page.Chats,
            Key.D2 => Page.Contacts,
            Key.D3 => Page.Map,
            Key.D4 => Page.Tools,
            Key.D5 => Page.Radio,
            Key.D6 => Page.Settings,
            Key.D7 when vm.CoreScope is not null => Page.CoreScope,
            _ => null,
        };
        if (page is { } p) { vm.Navigate(p); e.Handled = true; return; }
        if (e.Key == Key.B) { vm.ToggleNav(); e.Handled = true; return; }
        if (e.Key == Key.N) { vm.Navigate(Page.Chats); vm.Chats.NewChatCommand.Execute(null); e.Handled = true; }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
#pragma warning disable CS0618
        var text = e.Data.GetText();
#pragma warning restore CS0618
        if (Vm is { } vm && text?.Trim() is { } t && t.StartsWith("meshcore://", StringComparison.OrdinalIgnoreCase))
            _ = DeepLinks.HandleAsync(t, vm);
    }
}
