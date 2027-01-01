using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ChatsView : UserControl
{
    public static readonly DirectProperty<ChatsView, bool> IsNarrowProperty =
        AvaloniaProperty.RegisterDirect<ChatsView, bool>(nameof(IsNarrow), v => v.IsNarrow);
    private bool _isNarrow;
    public bool IsNarrow
    {
        get => _isNarrow;
        private set => SetAndRaise(IsNarrowProperty, ref _isNarrow, value);
    }

    private ChatsViewModel? _vm;
    private bool _phone;

    public ChatsView()
    {
        InitializeComponent();
        ThreadContent.DataTemplates.Add(new FuncDataTemplate(item => item is ConversationViewModel,
            (_, _) => TakeThread(), supportsRecycling: true));
        void UpdateWidth() => Dispatcher.UIThread.Post(ApplyLayout);
        AttachedToVisualTree += (_, _) =>
        {
            _phone = this.FindAncestorOfType<MobileShell>() != null;
            if (_phone)
            {
                Split.Margin = new Thickness(6, 3, 6, 4);
                ListHeading.Margin = new Thickness(10, 3, 5, 2);
                ListTitle.FontSize = 20;
                ChatSearch.Margin = new Thickness(6, 1, 6, 5);
            }
            AppHost.Core.Settings.Changed += UpdateWidth;
            BindChats(DataContext as ChatsViewModel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            AppHost.Core.Settings.Changed -= UpdateWidth;
            PreparedThread = null;
            BindChats(null);
        };
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) BindChats(DataContext as ChatsViewModel);
        };
        Split.SizeChanged += (_, _) => ApplyLayout();
        ConversationList.SizeChanged += (_, _) => FitMini();
        ChatListPane.SizeChanged += (_, e) => FilterStrip.Classes.Set("wideFilters", e.NewSize.Width >= 395);
        void SaveWidth()
        {
            if (IsNarrow) return;
            var width = Math.Round(Split.ColumnDefinitions[0].Width.Value);
            if (width >= 232 && width != AppHost.Core.Settings.Current.ChatSidebarWidth)
                AppHost.Core.Settings.Update(s => s.ChatSidebarWidth = width);
        }
        SidebarSplitter.DragCompleted += (_, _) => SaveWidth();
        SidebarSplitter.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) SaveWidth(); };
        // Section headings sit in the list like rows but can't be selected (containers are reused, so set both ways).
        ConversationList.ContainerPrepared += (_, e) =>
        {
            if (e.Container is not ListBoxItem item) return;
            var header = ConversationList.ItemFromContainer(item) is ChatSectionHeader;
            item.Classes.Set("sectionheader", header);
        };
        // Clicking the chat that is already open: a chat marked unread while open counts as opened again.
        ConversationList.AddHandler(TappedEvent, (_, e) =>
        {
            if (DataContext is ChatsViewModel vm && (e.Source as Control)?.DataContext is ConversationListItem row) vm.ReopenActive(row.Key);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    // No saved chat: prepare an unbound shell. Never select a conversation,
    // read its messages or retain an active timer while Home is visible.
    internal ConversationView? PreparedThread { get; private set; }
    private bool _openedThread;

    private ConversationView TakeThread()
    {
        _openedThread = true;
        var view = PreparedThread ?? new ConversationView();
        PreparedThread = null;
        return view;
    }

    internal void PrepareEmptyThread(ContentControl host, MainWindowViewModel main)
    {
        if (_openedThread || PreparedThread != null || _vm is not { Active: null, Conversations.Count: > 0 }) return;
        var thread = PreparedThread = new ConversationView();
        // A detached ApplyTemplate skips inherited styles and the virtual list's
        // first layout. Use the hidden host once, then return the empty shell to
        // the pool before anything can be drawn or receive input.
        thread.DataContext = null;
        try
        {
            ThreadPane.Children.Add(thread);
            thread.PrepareLayout(ConversationViewModel.LayoutRow(main));
            PrepareViewport(host);
        }
        finally
        {
            thread.PrepareLayout(null);
            ThreadPane.Children.Remove(thread);
            thread.ClearValue(DataContextProperty);
        }
        // Split the first viewport over idle turns. A click immediately takes
        // ownership of whatever is ready and stops the remaining preparation.
        int remaining = _phone ? 4 : 6;
        void PrepareRow()
        {
            if (PreparedThread != thread || !IsLoaded || _vm is not { Active: null, Carto.Foreground: true } ||
                TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized }) return;
            thread.PrepareEmptyRow();
            if (--remaining > 0) Dispatcher.UIThread.Post(PrepareRow, DispatcherPriority.ApplicationIdle);
        }
        Dispatcher.UIThread.Post(PrepareRow, DispatcherPriority.ApplicationIdle);
    }

    // Build actions only on demand, for the original item even if the virtualized
    // list rebinds the container while its context menu is open.
    private void ChatMenuRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || _vm is not { } vm || e.Source is not Control source) return;
        var pointer = e.TryGetPosition(null, out _);
        var owner = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
        if (!pointer && owner == null && ConversationList.SelectedIndex >= 0)
            owner = ConversationList.ContainerFromIndex(ConversationList.SelectedIndex) as ListBoxItem;
        if (owner is not { ContextMenu: null, DataContext: ConversationListItem item }) return;

        var menu = new ContextMenu();
        void Add(string label, string icon, System.Windows.Input.ICommand command)
        {
            var action = new MenuItem { Header = label, Command = command, CommandParameter = item };
            if (this.TryFindResource(icon, ActualThemeVariant, out var value) && value is Geometry glyph)
                action.Icon = new PathIcon { Classes = { "small" }, Data = glyph };
            menu.Items.Add(action);
        }

        Add(item.IsUnread ? L.T("Mark as read") : L.T("Mark as unread"),
            item.IsUnread ? "Icon.CheckAll" : "Icon.EmailOutline", vm.ToggleReadStateCommand);
        Add(item.IsMuted ? L.T("Unmute notifications") : L.T("Mute notifications"),
            item.IsMuted ? "Icon.BellOutline" : "Icon.BellOffOutline", vm.ToggleMuteCommand);
        Add(item.IsPinned ? L.T("Unpin") : L.T("Pin"),
            item.IsPinned ? "Icon.Pin" : "Icon.PinOutline", vm.TogglePinCommand);
        Add(L.T("Background & colours…"), "Icon.PaletteOutline", vm.CustomizeAppearanceCommand);
        menu.Items.Add(new Separator());
        Add(L.T("Clear history…"), "Icon.DeleteOutline", vm.ClearConversationCommand);

        owner.ContextMenu = menu;
        menu.PlacementTarget = owner;
        if (!pointer) menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
        owner.DataContextChanged += Dismiss;
        owner.DetachedFromVisualTree += Dismiss;
        menu.Closed += Closed;
        e.Handled = true;
        menu.Open(owner);

        void Dismiss(object? sender, EventArgs args) => menu.Close();
        void Closed(object? sender, RoutedEventArgs args)
        {
            owner.DataContextChanged -= Dismiss;
            owner.DetachedFromVisualTree -= Dismiss;
            menu.Closed -= Closed;
            menu.PlacementTarget = null;
            owner.ContextMenu = null;
        }
    }

    private void BindChats(ChatsViewModel? vm)
    {
        if (_vm != null)
        {
            _vm.PropertyChanged -= OnChatChanged;
            _vm.ListRows.CollectionChanged -= RowsChanged;
            _vm.Carto.PropertyChanged -= CartoChanged;
        }
        _vm = vm;
        if (vm == null) return;
        vm.PropertyChanged += OnChatChanged;
        if (CartoViewModel.Available)
        {
            vm.ListRows.CollectionChanged += RowsChanged;
            vm.Carto.PropertyChanged += CartoChanged;
        }
        ApplyLayout();
    }

    private void RowsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => FitMini();
    private void CartoChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CartoViewModel.ShowChats)) FitMini();
    }

    // Hidden controls measure a single row. Give virtualization one synchronous
    // layout pass while the host is transparent and non-interactive. No page
    // selection, message reads, media fetches or Carto subscriptions are needed.
    internal void PrepareViewport(ContentControl host)
    {
        var thread = ThreadPane.GetVisualDescendants().OfType<ConversationView>().FirstOrDefault();
        if (thread == null || host.IsVisible || ChatMini.Child is not { } mini) return;
        try
        {
            mini.IsVisible = false;
            host.IsHitTestVisible = false;
            host.Opacity = 0;
            host.SetCurrentValue(IsVisibleProperty, true);
            thread.PositionLatestPage();
            host.UpdateLayout();
            if (thread.DataContext == null) return;
            // On a late restore the scroller can start without an extent.
            // Once measured, prime the actual target instead of leaving the
            // first real visit to replace a viewport of unrelated rows.
            thread.PositionLatestPage();
            host.UpdateLayout();
        }
        finally
        {
            host.SetCurrentValue(IsVisibleProperty, false);
            host.Opacity = 1;
            host.IsHitTestVisible = true;
            mini.IsVisible = true;
        }
    }

    private void FitMini()
    {
        if (_vm == null || !CartoViewModel.Available) return;
        // Calculate from the unsplit space, including the card if already docked.
        // Never reduce the history pane, cover a row or add a scrollbar just for a map.
        var space = ConversationList.Bounds.Height + (ChatMini.IsVisible ? ChatMini.Bounds.Height : 0);
        // On a phone the narrow list is its own screen. Never dock into a thread.
        var canDock = !IsNarrow || (_phone && _vm.Active == null);
        ChatMini.IsVisible = canDock && _vm.Carto.ShowChats &&
            space >= ChatMini.Height + 12 + Math.Max(2, _vm.ListRows.Count) * 57;
    }

    internal event Action? ActiveThreadChanged;

    private void OnChatChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ChatsViewModel.Active)) return;
        if (IsNarrow) ApplyLayout();
        ActiveThreadChanged?.Invoke();
    }

    private void ApplyLayout()
    {
        var width = Split.Bounds.Width;
        if (_vm == null || width <= 0) return;
        IsNarrow = width < 760;
        FitMini();
        var listOnly = IsNarrow && _vm.Active == null;
        ChatListPane.IsVisible = !IsNarrow || listOnly;
        ThreadPane.IsVisible = !listOnly;
        SidebarSplitter.IsVisible = !IsNarrow;
        var column = Split.ColumnDefinitions[0];
        column.MinWidth = IsNarrow ? 0 : 244;
        column.MaxWidth = IsNarrow ? double.PositiveInfinity : Math.Min(width - 410, 470);
        column.Width = IsNarrow
            ? (listOnly ? new GridLength(1, GridUnitType.Star) : new GridLength(0))
            : new GridLength(Math.Clamp(AppHost.Core.Settings.Current.ChatSidebarWidth, column.MinWidth, column.MaxWidth));
        Split.ColumnDefinitions[1].Width = new GridLength(IsNarrow ? 0 : 8);
        Split.ColumnDefinitions[2].Width = listOnly ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }

    internal void BackToList()
    {
        if (!IsNarrow || _vm?.Active == null) return;
        if (_vm.Active.Finding) { _vm.Active.CloseFind(); return; }
        if (_vm.Active.InspectionOpen)
        {
            _vm.Active.CloseInspectionCommand.Execute(null);
            return;
        }
        _vm.CloseActive();
        Dispatcher.UIThread.Post(() =>
        {
            if (ChatListPane.IsEffectivelyVisible && _vm?.Active == null) ConversationList.Focus();
        }, DispatcherPriority.Background);
    }

    private void ClearChatSearch(object? sender, RoutedEventArgs e)
    {
        if (_vm == null) return;
        _vm.Search = "";
        ChatSearch.Focus();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
            _vm?.Active is { } active)
        {
            active.OpenFind();
            this.GetVisualDescendants().OfType<ConversationView>().FirstOrDefault()?.FocusFind();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        if (_vm?.Active is { Finding: true } searching)
        {
            searching.CloseFind();
            e.Handled = true;
            return;
        }
        if (ChatSearch.IsKeyboardFocusWithin && !string.IsNullOrEmpty(_vm?.Search))
            ClearChatSearch(this, e);
        else if (_vm?.Active is { InspectionOpen: true } chat)
        {
            chat.CloseInspectionCommand.Execute(null);
            e.Handled = true;
        }
        else if (IsNarrow && _vm?.Active != null)
        {
            BackToList();
            e.Handled = true;
        }
    }
}
