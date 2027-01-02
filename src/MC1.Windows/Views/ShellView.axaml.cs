using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Animation;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ShellView : UserControl
{
    public ShellView() : this(false) { }

    // These broad gradients need less resolution than the particles and text.
    // Keep the full 1440 x 900 layout, but cache it at 2/3 scale once per theme.
    private bool _skyQueued;

    private void QueueSky()
    {
        if (!IsLoaded || _skyQueued) return;
        _skyQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _skyQueued = false;
            if (!IsLoaded) return;
            var old = SkyBitmap.Source as IDisposable;
            SkyBitmap.Source = null;
            old?.Dispose();
            SkyArtwork.IsVisible = true;
            if (Services.Appearance.Brightness <= 0) return;
            var size = new PixelSize(960, 600);
            var layout = new Size(size.Width, size.Height);
            SkyArtwork.Measure(layout);
            SkyArtwork.Arrange(new Rect(layout));
            Avalonia.Media.Imaging.RenderTargetBitmap? image = null;
            try
            {
                image = new(size);
                image.Render(SkyArtwork);
                SkyBitmap.Source = image;
                SkyArtwork.IsVisible = false;
            }
            catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
            {
                // The original vector artwork still works on a backend without offscreen rendering.
                image?.Dispose();
            }
        }, DispatcherPriority.Background);
    }

    private readonly bool _mobile;

    internal ShellView(bool mobile)
    {
        _mobile = mobile;
        InitializeComponent();
        // The mobile shell draws the vector sky directly. Desktop caches it and
        // only recaptures it on a palette change, never on a brightness drag.
        (Avalonia.Media.Color, Avalonia.Media.Color, Avalonia.Media.Color)? colours = null;
        void RefreshAppearance()
        {
            var opacity = Services.Appearance.Brightness;
            var next = (Services.Appearance.Primary, Services.Appearance.Secondary, Services.Appearance.Background);
            Backdrop.Opacity = opacity;
            Horizon.Opacity = opacity;
            CartoBackground.Opacity = opacity * .475;
            if (!mobile && (colours != next || (opacity > 0) != (SkyBitmap.Source != null)))
                QueueSky();
            colours = next;
            UpdateMotion();
        }
        Loaded += (_, _) => { Services.Appearance.Changed += RefreshAppearance; RefreshAppearance(); };
        Unloaded += (_, _) => Services.Appearance.Changed -= RefreshAppearance;
        DetachedFromVisualTree += (_, _) => _dismissCarto?.Invoke();
        // A prepared viewport can already have all its rows. Resume deferred
        // media and refresh timestamps on real navigation only.
        ChatsHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && ChatsHost.IsVisible && DataContext is MainWindowViewModel { IsChatsShown: true })
                ChatsHost.GetVisualDescendants().OfType<ConversationView>().FirstOrDefault()?.RefreshVisibleTimes(prepareMedia: true);
        };
        // Animate the incoming surface only. Retain the chat viewport and never
        // make a fading surface intercept navigation or input.
        ActivePage.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty && ActivePage.Content != null && IsLoaded)
                RevealMobile(ActivePage);
        };
        ChatsHost.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && ChatsHost.IsVisible && IsLoaded && DataContext is MainWindowViewModel { IsChatsShown: true })
                RevealMobile(ChatsHost);
        };
        NavigationSize.IsVisible = !mobile;
        AddHandler(PointerPressedEvent, (_, _) => Horizon.YieldForInput(), RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, (_, _) => Horizon.YieldForInput(), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, _) => Horizon.YieldForInput(), RoutingStrategies.Tunnel);
        Loaded += (_, _) => QueueChats();
        DataContextChanged += (_, _) => QueueChats();
        if (mobile) ConfigurePhone();
        else
        {
            Loaded += (_, _) => QueueSky();
            ActualThemeVariantChanged += (_, _) => QueueSky();
            Unloaded += (_, _) =>
            {
                var old = SkyBitmap.Source as IDisposable;
                SkyBitmap.Source = null;
                SkyArtwork.IsVisible = true;
                old?.Dispose();
            };
        }
        // Re-read the motion preference on interaction, including after a settings change.
        void UpdateMotion() => TabStrip.Classes.Set("motion",
            Horizon.InForeground && Services.Appearance.MotionEnabled);
        TabStrip.AddHandler(PointerPressedEvent, (_, _) => UpdateMotion(), RoutingStrategies.Tunnel);
        MobileActions.AddHandler(PointerPressedEvent, (_, _) => UpdateMotion(), RoutingStrategies.Tunnel);
        // The second tap on Chats steps back. A first tap from another tab must
        // still return to the same conversation, so capture the selection before it changes.
        (IPointer Pointer, NavItem Tab, bool Reselected)? press = null;
        TabBar.AddHandler(PointerPressedEvent, (_, e) =>
        {
            press = null;
            if ((e.Source as Control)?.DataContext is not NavItem item ||
                !e.GetCurrentPoint(TabBar).Properties.IsLeftButtonPressed) return;
            bool reselected = item == TabBar.SelectedItem;
            press = (e.Pointer, item, reselected);

            // Select on primary desktop mouse down, before a child can consume
            // the press. Leave the normal ListBox focus and touch handling intact.
            if (!mobile && !reselected && !e.Handled && e.Pointer.Type == PointerType.Mouse &&
                e.KeyModifiers == KeyModifiers.None && DataContext is MainWindowViewModel main)
                main.Navigate(item.Page);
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
            if (!mobile) ArrangeNavigation(e.NewSize);
            NavigationSize.IsVisible = !mobile && e.NewSize.Width >= 600;
            HeaderPins.IsVisible = !mobile && e.NewSize.Width >= 1220;
            VersionTag.IsVisible = e.NewSize.Width >= 960;
            SearchHint.IsVisible = e.NewSize.Width >= 800;
            HeaderBattery.IsVisible = e.NewSize.Width >= 840;
            FullName.IsVisible = e.NewSize.Width >= 640;
            ShortName.IsVisible = !FullName.IsVisible;
            StatusCaption.MaxWidth = e.NewSize.Width < 640 ? 92 : 159;
            TabStrip.Classes.Set("short", e.NewSize.Height < (mobile ? 480 : 640));
            if (mobile)
            {
                // The IME can leave very little room, especially in landscape.
                Header.IsVisible = e.NewSize.Height >= 460;
                TabStrip.IsVisible = e.NewSize.Height >= 360;
                ShortName.IsVisible = !FullName.IsVisible && e.NewSize.Width >= 360;
                ConnectionArrow.IsVisible = e.NewSize.Width >= 480;
                RegionCaption.MaxWidth = Math.Clamp(e.NewSize.Width - (ShortName.IsVisible ? 268 : 224), 52, 106);
                if (e.NewSize.Width < 640)
                    StatusCaption.MaxWidth = Math.Clamp(e.NewSize.Width - (ShortName.IsVisible ? 322 : 280), 47, 135);
            }
        };
        ConnectionLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (ConnectionLayer.IsVisible) ClosePanel.Focus();
            else
            {
                if (ConnectionButton.IsEffectivelyVisible) ConnectionButton.Focus();
                QueueChats();
            }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !ConnectionLayer.IsVisible) return;
            (DataContext as MainWindowViewModel)?.CloseConnection();
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SearchLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            if (SearchLayer.IsVisible)
                Dispatcher.UIThread.Post(() => { if (Query.IsEffectivelyVisible) Query.Focus(); });
            else QueueChats();
        };
    }

    // AutoConnectOnLaunch may already have restored a conversation on Home.
    // Prepare that same view while idle, without opening a chat or marking it read.
    private void QueueChats()
    {
        if (!IsLoaded || DataContext is not MainWindowViewModel main || main.CurrentPage != main.Home ||
            TopLevel.GetTopLevel(this) is not { } root || main.ChatsPage != null) return;
        Queue();

        // Let the list receive channels as they sync, even if it starts empty.
        // If a startup overlay blocks this idle pass, its close requeues it.
        // Opening Chats immediately still wins over any queued preparation.
        void Queue() => DispatcherTimer.RunOnce(() =>
        {
            if (!IsLoaded || !IsEffectivelyVisible || DataContext != main || root is Window { WindowState: WindowState.Minimized } ||
                main.CurrentPage != main.Home || main.ChatsPage != null || main.ConnectionOpen || main.Search.IsOpen) return;
            main.ChatsPage = main.Chats;
            ChatsHost.ApplyTemplate();
            ChatsHost.Presenter?.UpdateChild();
            if (ChatsHost.Presenter?.Child is ChatsView list && ActivePage.Bounds.Size is { Width: > 0, Height: > 0 } size)
            {
                list.Measure(size);
                list.Arrange(new Rect(size));
                // Radio sync can restore the selected thread well after this
                // first idle pass. Warm only that thread, never select one.
                if (ChatsHost.IsVisible) return;
                list.ActiveThreadChanged += PrepareThread;
                ChatsHost.PropertyChanged += OnFirstShow;
                PrepareThread();

                void PrepareThread()
                {
                    var active = main.Chats.Active;
                    // Yield between preparing the shell and its one viewport.
                    // Input, notification navigation and overlays take priority.
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (!IsLoaded || !IsEffectivelyVisible || DataContext != main || main.CurrentPage != main.Home ||
                            main.Chats.Active != active || ChatsHost.IsVisible || ChatsHost.Presenter?.Child != list ||
                            root is Window { WindowState: WindowState.Minimized } || main.ConnectionOpen || main.Search.IsOpen ||
                            main.Carto.Expanded || !main.Carto.Foreground) return;
                        if (active == null)
                        {
                            list.PrepareEmptyThread(ChatsHost, main);
                            return;
                        }
                        // A late selection can still have an unmeasured template.
                        list.Measure(ActivePage.Bounds.Size);
                        list.Arrange(new Rect(ActivePage.Bounds.Size));
                        list.PrepareViewport(ChatsHost);
                    }, DispatcherPriority.ApplicationIdle);
                }

                void OnFirstShow(object? sender, AvaloniaPropertyChangedEventArgs e)
                {
                    var replaced = e.Property == ContentControl.ContentProperty && ChatsHost.Content != main.Chats;
                    if (!replaced && (e.Property != IsVisibleProperty || !ChatsHost.IsVisible || !main.IsChatsShown)) return;
                    ChatsHost.PropertyChanged -= OnFirstShow;
                    list.ActiveThreadChanged -= PrepareThread;
                    if (!replaced) FocusFirstThread();
                }
            }
        }, TimeSpan.FromMilliseconds(150), DispatcherPriority.ApplicationIdle);

        void FocusFirstThread()
        {
            // Finish navigation (including an unread divider or search target)
            // before the first layout can realize an intermediate viewport.
            var active = main.Chats.Active;
            if (active == null) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (ChatsHost.IsEffectivelyVisible && DataContext == main && main.Chats.Active == active &&
                    !main.Search.IsOpen && !main.ConnectionOpen)
                    ChatsHost.GetVisualDescendants().OfType<ConversationView>().FirstOrDefault()?.PositionLatestPage();
            }, DispatcherPriority.Send);
            if (_mobile) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (ChatsHost.IsEffectivelyVisible && DataContext == main && !main.Search.IsOpen && !main.ConnectionOpen)
                    ChatsHost.GetVisualDescendants().OfType<ConversationView>().FirstOrDefault()?.FocusComposer();
            }, DispatcherPriority.Background);
        }
    }

    internal bool InForeground
    {
        set
        {
            Horizon.InForeground = value;
            if (DataContext is MainWindowViewModel main) main.Carto.Foreground = value;
        }
    }

    private Action? _dismissCarto;
    private WindowState? _restoreState;
    private bool _openingCarto;
    internal bool CartoOpen => _dismissCarto != null;

    internal void CartoEscape()
    {
        if (_restoreState is { } state && TopLevel.GetTopLevel(this) is Window window)
        {
            window.WindowState = state;
            _restoreState = null;
        }
        else _dismissCarto?.Invoke();
    }

    internal async void OpenCarto()
    {
        if (!CartoViewModel.Available || CartoOpen || _openingCarto ||
            DataContext is not MainWindowViewModel main || TopLevel.GetTopLevel(this) is not { } top) return;
        _openingCarto = true;
        try
        {
            if (!await BeaconViewModel.EnsureRegionAsync() || !IsLoaded || DataContext != main) return;
            var state = main.Carto;
            state.Refresh();
            var live = new CartoExpandedView { DataContext = state };
            var focus = top.FocusManager?.GetFocusedElement() as Control;
            void Fullscreen()
            {
                if (top is not Window window) return;
                if (_restoreState != null) CartoEscape();
                else
                {
                    _restoreState = window.WindowState;
                    window.WindowState = WindowState.FullScreen;
                }
            }
            void Dismiss()
            {
                if (_dismissCarto == null) return;
                _dismissCarto = null;
                state.CloseRequested -= Dismiss;
                live.BackRequested -= Dismiss;
                live.FullscreenRequested -= Fullscreen;
                CloseCartoHost(state);
                if (IsLoaded && main.SelectedNav.Page == Page.Chats) main.Chats.SetVisible(true);
                if (focus?.IsEffectivelyVisible == true) focus.Focus();
            }
            _dismissCarto = Dismiss;
            state.CloseRequested += Dismiss;
            live.BackRequested += Dismiss;
            live.FullscreenRequested += Fullscreen;
            if (main.IsChatsShown) main.Chats.SetVisible(false);
            state.Expanded = true;
            CartoHost.Content = live;
            CartoHost.ApplyTemplate();
            CartoHost.Presenter?.UpdateChild();
            live.Open(state, top is Window);
        }
        finally { _openingCarto = false; }
    }

    private void CloseCartoHost(CartoViewModel state)
    {
        CartoHost.Content = null;
        var presenter = CartoHost.Presenter;
        presenter?.UpdateChild();
        if (_restoreState != null) CartoEscape();
        state.Expanded = false;

        // Invalidation alone leaves the last peer list alive until the next
        // query. A hidden host may never get another one. Refresh only peers
        // that already exist, including the shell's flattened child list.
        if (presenter != null && ControlAutomationPeer.FromElement(presenter) is { } peer)
        {
            peer.GetChildren();
            if (CartoHost.GetVisualParent() is Control parent)
                ControlAutomationPeer.FromElement(parent)?.GetChildren();
        }
    }

    private static void RevealMobile(Control target)
    {
        if (!Services.Appearance.MotionEnabled || !target.IsEffectivelyVisible) return;
        target.Transitions = null;
        target.Opacity = .78;
        target.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(155) }
        };
        target.Opacity = 1;
    }

    private void ToastLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not Border { DataContext: ToastItem item } toast || item.Closing) return;
        if (item.Animated)
            toast.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = ToastItem.FadeDuration }
            };
        item.Opacity = 1;
    }

    private void ConfigurePhone()
    {
        ActivePage.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty && ActivePage.IsLoaded) RevealMobile(ActivePage);
        };
        ConnectionLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && ConnectionLayer.IsVisible) RevealMobile(ConnectionCard);
        };
        Header.Height = 50;
        Header.Margin = new Thickness(8, 0);
        BrandMark.Width = BrandMark.Height = 26;
        BrandMark.Margin = new Thickness(0, 0, 6, 0);
        ShortName.FontSize = 14;
        StatusCaption.FontSize = RegionCaption.FontSize = 12;
        SearchButton.Margin = new Thickness(0, 0, 6, 0);
        ConnectionButton.Padding = new Thickness(8, 6);
        RegionCaption.TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis;
        ConnectionDetails.Spacing = 5;
        SearchButton.MinHeight = SearchButton.MinWidth = ConnectionButton.MinHeight = 48;
        TabStrip.Margin = new Thickness(6, 2, 6, 4);
        TabStrip.Padding = new Thickness(3);
        TabStrip.CornerRadius = new CornerRadius(28);
        TabBar.SelectionChanged += (_, _) => More.Classes.Set("chosen",
            TabBar.SelectedItem is NavItem { Page: Page.Tools or Page.Radio or Page.Settings or Page.CoreScope });
        TabColumns.ColumnDefinitions = new ColumnDefinitions("4*,*,0");
        More.IsVisible = MobileActions.IsVisible = true;
        RadioLink.IsVisible = false;
        MenuTitle.Text = L.T("More");
        MenuContent.Spacing = 5;
        ClosePanel.MinWidth = ClosePanel.MinHeight = 48;
        // Preserve the desktop selection and unread bindings. Less frequent pages live in More.
        TabBar.ContainerPrepared += (_, e) =>
        {
            if (TabBar.ItemFromContainer(e.Container) is NavItem tab)
                e.Container.IsVisible = tab.Page is Page.Home or Page.Chats or Page.Contacts or Page.Map;
        };
        ConnectionCard.Margin = SearchCard.Margin = new Thickness(8);
        ConnectionCard.Width = Notifications.Width = double.NaN;
        ConnectionCard.MaxWidth = Notifications.MaxWidth = 420;
        ConnectionCard.HorizontalAlignment = Notifications.HorizontalAlignment = HorizontalAlignment.Stretch;
        ConnectionCard.VerticalAlignment = VerticalAlignment.Bottom;
        ConnectionCard.Padding = new Thickness(10);
        Notifications.Margin = new Thickness(8);
        CloseSearch.Content = L.T("Close");
        Query.Watermark = L.T("Search");
        SearchKeys.IsVisible = false;
    }

    private bool _rail;
    private void ArrangeNavigation(Size size)
    {
        // Reuse the same list so selection, keyboard focus, unread badges and
        // the larger touch targets survive resizing or switching displays.
        bool rail = size.Width >= 1100 && size.Height >= 660;
        if (rail == _rail) return;
        _rail = rail;
        DockPanel.SetDock(TabStrip, rail ? Dock.Left : Dock.Bottom);
        TabStrip.Width = rail ? 92 : double.NaN;
        TabStrip.Margin = rail ? new Thickness(9, 7, 4, 10) : new Thickness(12, 2, 12, 12);
        TabStrip.CornerRadius = new CornerRadius(rail ? 24 : 36);
        TabColumns.ColumnDefinitions = new ColumnDefinitions(rail ? "*,0,0" : "*,0,Auto");
        TabColumns.RowDefinitions = new RowDefinitions(rail ? "*,Auto" : "*");
        NavigationSize.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetColumn(NavigationSize, rail ? 0 : 2);
        Grid.SetRow(NavigationSize, rail ? 1 : 0);
        if (TabBar.ItemsPanelRoot is Avalonia.Controls.Primitives.UniformGrid panel)
        {
            panel.Rows = rail ? 0 : 1;
            panel.Columns = rail ? 1 : 0;
        }
        else
        {
            TabBar.Loaded += OnDockLoaded;
        }
    }

    private void OnDockLoaded(object? sender, RoutedEventArgs args)
    {
        TabBar.Loaded -= OnDockLoaded;
        if (TabBar.ItemsPanelRoot is Avalonia.Controls.Primitives.UniformGrid panel)
        {
            panel.Rows = _rail ? 0 : 1;
            panel.Columns = _rail ? 1 : 0;
        }
    }

    private void NavigateFromMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name } || !Enum.TryParse<Page>(name, out var page) ||
            DataContext is not MainWindowViewModel main) return;
        main.CloseConnection();
        main.Navigate(page);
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
            vm.DismissToast(t, activate: true);
            e.Handled = true;
        }
    }
}
