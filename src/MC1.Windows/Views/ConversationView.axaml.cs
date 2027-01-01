using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ConversationView : UserControl
{
    private ConversationViewModel? _vm;
    private bool _stickToBottom = true;
    private int _newMessages;
    private bool _openedAtDivider;
    private MessageItemViewModel? _anchor;
    private int _scrollRequest;
    private int _restoringRequest = -1;
    private bool _placingMessage;
    private (MessageItemViewModel Message, double Top)? _readingAnchor;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };

    public ConversationView()
    {
        InitializeComponent();
        InitializeChatInput();
        _clock.Tick += (_, _) => RefreshVisibleTimes();
        AttachedToVisualTree += (_, _) =>
        {
            if (OperatingSystem.IsAndroid() || this.FindAncestorOfType<MobileShell>() is not null)
                UsePhoneLayout();
            _clock.Start();
            PrimeFirstViewport();
            if (_vm != null) _vm.LeavingChat += RememberPosition;
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _clock.Stop();
            ResetTouch();
            if (_vm != null)
            {
                _vm.LeavingChat -= RememberPosition;
                RememberPosition();
            }
        };
        Workspace.SizeChanged += (_, _) => ArrangeInspector();
        InspectorSplitter.DragCompleted += (_, _) => RememberPanelWidth();
        InspectorSplitter.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) RememberPanelWidth(); };
        Composer.AddHandler(KeyDownEvent, Composer_OnKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // A user scroll can also cause the virtual panel to measure new rows.
        // Let that input take precedence over a coincident layout correction.
        Scroller.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y != 0) StartUserScroll(towardsHistory: e.Delta.Y > 0);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Record reaching the current end immediately after input. Realizing
        // the last rows can grow the extent again before ScrollChanged fires.
        Scroller.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (e.Delta.Y < 0) FollowIfAtEnd();
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown or Key.Home or Key.End)
                StartUserScroll(towardsHistory: e.Key is Key.Up or Key.PageUp or Key.Home);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Scroller.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Down or Key.PageDown or Key.End) FollowIfAtEnd();
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        Scroller.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if ((_stickToBottom || _readingAnchor != null || _placingMessage) && e.GetCurrentPoint(Scroller).Properties.IsLeftButtonPressed &&
                (e.Pointer.Type == PointerType.Touch ||
                 e.Source is Visual v && v.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>() != null))
                StartUserScroll();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Scroller.ScrollChanged += (_, e) =>
        {
            if (_placingMessage) return;
            var distance = Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y;
            if (_readingAnchor is { } saved && (e.ExtentDelta.Y != 0 || e.ViewportDelta != default) &&
                !AtReadingPosition(saved.Message, saved.Top))
            {
                // A delayed receipt, preview or resize can revise estimates long
                // after navigation. Restore from the message, never from that estimate.
                PlaceMessage(saved.Message, saved.Top, restoring: true);
                return;
            }
            // Measuring variable-height rows can change both extent and offset at once.
            // Keep following the end for either direction of reflow, including when
            // reception badges shrink the estimated extent but clip the last bubble.
            // An offset notification from the previous layout can also arrive
            // before a queued jump runs. Real scroll input clears _stickToBottom.
            if (_stickToBottom && (_pendingEnd == _scrollRequest || e.ExtentDelta.Y != 0 || e.ViewportDelta.Y != 0))
            {
                if (distance > 1) Scroller.ScrollToEnd();
                return;
            }
            // Even one small wheel step can mean the reader has left the end.
            // Resume following only when the viewport actually reaches it.
            SetReadingDistance(distance);
        };
        Scroller.SizeChanged += (_, _) => { if (_stickToBottom && !_placingMessage) ScrollToEnd(); };
    }

    internal void PrepareEmptyRow() => MessageList.PrepareEmptyRow();

    private bool _firstViewport;
    internal void PrepareLayout(MessageItemViewModel? placeholder)
    {
        MessageList.SetCurrentValue(ItemsControl.ItemsSourceProperty, placeholder == null ? null : new[] { placeholder });
        _firstViewport = placeholder == null;
    }

    private void PrimeFirstViewport()
    {
        // Home binds its shortcut before showing Chats in the same turn.
        // Supply the extent now so the first measure skips unrelated rows.
        if (!_firstViewport || _vm == null || !this.IsAttachedToVisualTree() ||
            MessageList.ItemsSource != _vm.Messages) return;
        _firstViewport = false;
        if (_vm.SearchMatch != null || _vm.ReadingPosition != null ||
            MessageList.ItemsPanelRoot is not Controls.MessageStackPanel panel) return;
        var index = _vm.HasNewDivider && _vm.Messages.FirstOrDefault(m => m.ShowNewDivider) is { } divider
            ? _vm.Messages.IndexOf(divider) : -1;
        panel.StartAt(Scroller, _vm.Messages.Count, index);
    }

    internal void RefreshVisibleTimes(bool prepareMedia = false)
    {
        if (_vm == null || MessageList == null) return;
        foreach (var row in MessageList.GetRealizedContainers())
        {
            if (row.DataContext is not MessageItemViewModel message) continue;
            if (prepareMedia) message.PrepareForDisplay();
            else message.RefreshTime();
        }
    }

    private void StartUserScroll(bool towardsHistory = false)
    {
        _openedAtDivider = false;
        if (_readingAnchor != null || _placingMessage)
        {
            _readingAnchor = null;
            _scrollRequest++;
            _placingMessage = false;
        }
        if (!_stickToBottom || Scroller.Offset.Y <= 0) return;
        _stickToBottom = false;
        // A packet can arrive on the radio thread before layout reports the
        // first upward scroll. A consumed gesture is reconciled below.
        if (towardsHistory) _vm?.SetFollowingLatest(false);
        // A gesture can be consumed by a child or end without moving the list.
        var request = _scrollRequest;
        Dispatcher.UIThread.Post(() =>
        {
            if (_scrollRequest == request) FollowIfAtEnd();
        }, DispatcherPriority.ContextIdle);
    }

    private void FollowIfAtEnd()
    {
        if (!_placingMessage && Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y <= 1)
            SetReadingDistance(0);
    }

    private bool _phoneLayout;

    private void UsePhoneLayout()
    {
        if (_phoneLayout) return;
        _phoneLayout = true;
        ThreadHeader.Padding = new Thickness(2, 1);
        ThreadHeader.Margin = new Thickness(0, 0, 0, 2);
        MessageList.Margin = new Thickness(7, 0);
        Composer.Padding = new Thickness(9, 3, 5, 3);
        PlusButton.Margin = new Thickness(0, 0, 4, 3);
        QuickButton.Width = QuickButton.Height = JumpButton.Height = SendButton.Height = SendButton.Width = PlusButton.Height = PlusButton.Width = 48;
        CloseReception.MinWidth = CloseReception.MinHeight = Composer.MinHeight = 48;
        QuickButton.CornerRadius = JumpButton.CornerRadius = SendButton.CornerRadius = PlusButton.CornerRadius =
            CloseReception.CornerRadius = new CornerRadius(24);
        PlusMenu.MaxWidth = ContactPanel.MaxWidth = EmojiPanel.MaxWidth = 256;

        // Reuse the avatar slot on a phone. An overlay covers the last visible
        // line, and an extra button in the composer crowds out long drafts.
        var jump = JumpButton;
        ((Panel)jump.Parent!).Children.Remove(jump);
        Grid.SetColumn(jump, 1);
        jump.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        jump.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        jump.Width = 48;
        jump.Margin = default;
        jump.Padding = new Thickness(2);
        JumpContent.Orientation = Avalonia.Layout.Orientation.Vertical;
        JumpContent.Spacing = 0;
        JumpText.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        JumpText.FontSize = 12;
        ThreadHeading.Children.Add(jump);
        UpdateJump(Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y);

        // Dock the composer before optional banners so it still fits above the keyboard.
        // Long drafts and suggestions scroll inside their own controls in a short viewport.
        ThreadDock.Children.Move(ThreadDock.Children.IndexOf(ComposerBar), 0);
        ToolTip.SetTip(SendButton, L.T("Send"));
        void SizeComposer(double height)
        {
            Composer.MaxHeight = Math.Clamp(height * .22, 48, 132);
            MentionList.MaxHeight = Math.Clamp(height * .26, 58, 180);
            ComposerBar.Padding = height < 320 ? new Thickness(4, 1) : new Thickness(5, 3);
        }
        void SizePhone(Size size)
        {
            SizeComposer(size.Height);
            // Don't truncate "Hashtag channel" into an unreadable sliver beside the controls.
            ChatSubtitle.IsVisible = size.Width >= 378 && size.Height >= 350;
        }
        SizePhone(Workspace.Bounds.Size);
        Workspace.SizeChanged += (_, e) => SizePhone(e.NewSize);

        // Advanced mode gets its own status line instead of squeezing it between actions.
        AdvancedBar.Padding = new Thickness(7, 2);
        AdvancedActions.RowDefinitions = new RowDefinitions("Auto,Auto");
        Grid.SetRow(AdvancedStatus, 1);
        Grid.SetColumn(AdvancedStatus, 0);
        Grid.SetColumnSpan(AdvancedStatus, 3);
        AdvancedStatus.Margin = new Thickness(6, 0, 6, 5);
    }

    private int _previousRows;

    // Bindings can supply the next draft after the parent's DataContextChanged.
    // Suppress undo snapshots throughout the entire transition between chats.
    protected override void OnDataContextBeginUpdate()
    {
        base.OnDataContextBeginUpdate();
        if (Composer is { } editor) editor.IsUndoEnabled = false;
    }

    protected override void OnDataContextEndUpdate()
    {
        base.OnDataContextEndUpdate();
        if (Composer is { } editor) editor.IsUndoEnabled = true;
        PrimeFirstViewport();
        if (_vm is { ReadingPosition: null }) PrimeLongThread();
    }

    // Resetting the list otherwise binds the old channel's viewport before the
    // correct one. Give the scroller an extent before the first row is bound.
    private void PrimeLongThread()
    {
        var previous = _previousRows;
        _previousRows = 0;
        if (previous <= 0 || MessageList.ItemCount == 0 ||
            MessageList.ItemsPanelRoot is not Controls.MessageStackPanel panel ||
            _vm is not { SearchMatch: null } chat ||
            Scroller.Viewport.Height <= 0 || !IsEffectivelyVisible || MessageList.ItemsSource != chat.Messages) return;
        // An unread marker can survive multiple switches. Starting at the
        // former offset, then at the tail, binds two unrelated pages first.
        var anchor = _readingAnchor?.Message ?? (chat.HasNewDivider ? chat.Messages.FirstOrDefault(m => m.ShowNewDivider) : null);
        var target = anchor == null ? -1 : chat.Messages.IndexOf(anchor);
        if (Math.Abs(MessageList.ItemCount - previous) > 40 ||
            (target >= 0 && MessageList.ContainerFromIndex(target) == null) ||
            (target < 0 && panel.FirstRealizedIndex > 0 && panel.LastRealizedIndex == MessageList.ItemCount - 1))
            panel.Prime(Scroller, MessageList.ItemCount, target);
    }

    // A hidden, restored list only has an estimated height. On first show that
    // estimate can land halfway up the thread. Avoid binding a throwaway page.
    internal void PositionLatestPage()
    {
        if (!IsEffectivelyVisible || (_readingAnchor != null && !_openedAtDivider) || Scroller is not { Viewport.Height: > 0 } ||
            MessageList is not { ItemCount: > 0 } list || _vm is not { SearchMatch: null } chat ||
            list.ItemsSource != chat.Messages || chat.ReadingPosition is { Id: not null }) return;
        _firstViewport = false;
        var index = list.ItemCount - 1;
        if (chat.HasNewDivider)
        {
            // Prime the correct page even in short threads. ScrollToDivider
            // still owns the precise inset and the final following/read state.
            var divider = _readingAnchor?.Message ?? chat.Messages.FirstOrDefault(m => m.ShowNewDivider);
            if (divider == null) return;
            index = chat.Messages.IndexOf(divider);
            if (index < 0) return;
        }
        else if (!_stickToBottom || _placingMessage) return;
        if (list.ContainerFromIndex(index) == null) list.ScrollIntoView(index);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _openedAtDivider = false;
        _scrollRequest++;
        _placingMessage = false;
        _readingAnchor = null;
        if (_vm is not null)
        {
            // Drafts belong to each conversation. Undo, selections and the contact
            // picker must never expose an earlier conversation after recycling.
            PlusButton.Flyout?.Hide();
            MoreButton.Flyout?.Hide();
            Composer.ClearSelection();
            _selStart = _selEnd = 0;
            _shareContacts.Clear();
            ContactList.ItemsSource = null;
            _vm.LeavingChat -= RememberPosition;
            _vm.MessagesAppended -= OnMessagesAppended;
            _vm.ReadingRestored -= RestoreSavedReading;
            _vm.FocusComposerRequested -= FocusComposer;
            _vm.DividerPlaced -= OnDividerPlaced;
            _vm.HistoryChanging -= PreserveReading;
            _vm.RevealRequested -= Reveal;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        ResetTouch();
        if (QuickButton.Flyout is { IsOpen: true } quick) quick.Hide();
        _vm = DataContext as ConversationViewModel;
        _newMessages = 0;
        _anchor = null;
        BindReception();
        ArrangeInspector();
        UpdateJump(0);
        ApplyAppearance();
        if (_vm is null) return;
        if (this.IsAttachedToVisualTree()) _vm.LeavingChat += RememberPosition;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.ReadingRestored += RestoreSavedReading;
        _vm.MessagesAppended += OnMessagesAppended;
        _vm.FocusComposerRequested += FocusComposer;
        _vm.DividerPlaced += OnDividerPlaced;
        _vm.HistoryChanging += PreserveReading;
        _vm.RevealRequested += Reveal;
        RestoreReading();
        // A touch user opens a chat to read it. Bring up the keyboard only on explicit input.
        if (!OperatingSystem.IsAndroid()) Dispatcher.UIThread.Post(FocusComposer, DispatcherPriority.Background);
    }

    private void RestoreSavedReading()
    {
        RestoreReading();
        PrimeLongThread();
    }

    private void RestoreReading()
    {
        if (_vm is null) return;
        _stickToBottom = true;
        _openedAtDivider = false;
        if (_vm.SearchMatch is { } match) Reveal(match);
        else if (_vm.ReadingPosition is { Id: not null } saved && _vm.Messages.FirstOrDefault(m => m.Id == saved.Id) is { } anchor)
        {
            _stickToBottom = false;
            // Saved.Pending already includes arrivals seen by this viewport before
            // leaving. Only add incoming rows after the saved tail on return.
            _openedAtDivider = saved.DividerId == saved.Id && anchor.ShowNewDivider;
            _newMessages = saved.Pending;
            int added = 0;
            for (var i = _vm.Messages.Count - 1; i >= 0; i--)
            {
                var message = _vm.Messages[i];
                if (message.Id == saved.LastId)
                {
                    _newMessages += added;
                    break;
                }
                if (!message.IsOutgoing) added++;
            }
            PlaceMessage(anchor, saved.Top, restoring: true);
        }
        else if (_vm.HasNewDivider) ScrollToDivider();
        else ScrollToEnd();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs pe)
    {
        if (pe.PropertyName == nameof(ConversationViewModel.Reception)) BindReception();
        if (pe.PropertyName == nameof(ConversationViewModel.Finding)) ToggleFindBar();
        if (pe.PropertyName == nameof(ConversationViewModel.Appearance)) ApplyAppearance();
        if (pe.PropertyName is nameof(ConversationViewModel.InspectedMessage) or nameof(ConversationViewModel.ReceptionPanelWidth))
            ArrangeInspector();
    }

    // Keep one set of controls for this workspace, never a cache of conversations.
    // A null local context also prevents inheriting the next chat while it loads.
    private void BindReception()
    {
        if (ReceptionHost == null) return;
        if (ReceptionHost.Child is MessageReceptionView panel)
            panel.DataContext = _vm?.Reception;
        else if (_vm?.Reception is { } reception)
            ReceptionHost.Child = new MessageReceptionView { DataContext = reception };
    }

    private void RememberPanelWidth()
    {
        if (!InspectorSplitter.IsVisible) return;
        var width = Math.Round(Workspace.ColumnDefinitions[2].Width.Value);
        if (width >= 330 && width != AppHost.Core.Settings.Current.ReceptionPanelWidth)
            AppHost.Core.Settings.Update(s => s.ReceptionPanelWidth = width);
    }

    private void ArrangeInspector()
    {
        var selected = _vm?.InspectedMessage;
        var anchor = selected ?? _anchor;
        var newSelection = selected != null && selected != _anchor;
        var restoring = _vm?.RestoringInspection == true;
        var position = anchor == null || restoring ? null : MessageContainer(anchor)?.TranslatePoint(default, Scroller);
        _anchor = selected;
        var dockRight = selected != null && Workspace.Bounds.Width >= 744;
        var overlay = selected != null && !dockRight;
        var wasOverlay = Grid.GetColumn(Inspector) == 0;
        var wasDocked = InspectorSplitter.IsVisible;
        var changingDock = overlay != wasOverlay;
        var pane = Workspace.ColumnDefinitions[2];
        pane.MinWidth = dockRight ? 330 : 0;
        pane.MaxWidth = dockRight ? Math.Min(620, Workspace.Bounds.Width - 408) : 0;
        pane.Width = new GridLength(dockRight ? Math.Clamp(_vm!.ReceptionPanelWidth, pane.MinWidth, pane.MaxWidth) : 0);
        Workspace.ColumnDefinitions[1].Width = new GridLength(dockRight ? 8 : 0);
        InspectorSplitter.IsVisible = dockRight;
        Grid.SetColumn(Inspector, overlay ? 0 : 2);
        // Keep the document laid out behind the full-height sheet to preserve its exact scroll position.
        ArrangeSheet(overlay, newSelection);
        ThreadCanvas.IsEnabled = !overlay;
        ThreadCanvas.IsHitTestVisible = !overlay;
        if (changingDock)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!IsEffectivelyVisible) return;
                if (overlay && !ThreadCanvas.IsEnabled) CloseReception.Focus();
                else if (_vm?.InspectionOpen == false && Scroller.IsEffectivelyVisible) Scroller.Focus();
            }, DispatcherPriority.Background);
        }
        // Rewrapping hundreds of earlier messages moves the selected one in the document.
        // Preserve its viewport position unless a header shortcut selected a distant row.
        // Reopening a docked inspector also changes the available width. Its selected
        // packet need not be the row the reader scrolled to before leaving this chat.
        // On a channel return RestoreReading owns the viewport. Revealing the
        // inspected packet too would force a second, often unrelated page.
        if (restoring || anchor == null || _restoringRequest == _scrollRequest) return;
        if (position == null)
        {
            // A header action can select a packet outside the realized window.
            if (newSelection)
            {
                _stickToBottom = false;
                PlaceMessage(anchor, 30);
            }
            return;
        }
        var y = position.Value.Y;
        var visible = y >= -40 && y < Scroller.Viewport.Height;
        // The sheet covers the document without resizing it. Avoid snapping a partially
        // clipped bubble to the top, or jumping back to it when the sheet is dismissed.
        if ((wasOverlay && selected == null) || (overlay && !wasDocked && visible)) return;
        if (!newSelection && !changingDock && (!visible || _stickToBottom)) return;
        _stickToBottom = false;
        // A dock changes the width of every virtual row. Keep the selected
        // message as the reading anchor through late badge and wrap passes,
        // just as on a channel restore. Scroll input cancels it immediately.
        PlaceMessage(anchor, visible ? Math.Max(0, y) : 30,
            restoring: visible && (dockRight || wasDocked));
    }

    private Control? MessageContainer(MessageItemViewModel message, bool realize = false)
    {
        var index = _vm?.Messages.IndexOf(message) ?? -1;
        if (index < 0) return null;
        if (realize && MessageList.ContainerFromIndex(index) == null)
        {
            MessageList.ScrollIntoView(index);
            MessageList.UpdateLayout();
        }
        return MessageList.ContainerFromIndex(index);
    }

    private void Reveal(MessageItemViewModel message)
    {
        _stickToBottom = false;
        PlaceMessage(message, 40);
    }

    // A tail append can change the estimated height of every virtual row above
    // us. Keep the first visible message at its current inset while reading.
    private void PreserveReading()
    {
        if (!_stickToBottom && !_placingMessage && VisibleAnchor() is { } anchor)
            PlaceMessage(anchor.Message, anchor.Top, restoring: true);
    }

    private void RememberPosition()
    {
        _previousRows = MessageList.ItemCount;
        // An arrival may still be restoring the viewport when the user
        // switches chats. Its saved anchor is more reliable than that layout.
        if (_vm == null || (_placingMessage && _readingAnchor == null) ||
            Scroller.Viewport.Height <= 0 || _vm.Finding && !_savingFindOrigin) return;
        if (_vm.Messages.Count == 0) { _vm.RememberPosition(null); return; }
        var selected = _vm.InspectedMessage;
        var depth = selected == null ? 0 : _vm.Messages.Count - _vm.Messages.IndexOf(selected);
        if (_stickToBottom)
        {
            _vm.RememberPosition(selected == null ? null : new ChatsViewModel.ReadingPosition(null, 0, depth, selected.Id));
            return;
        }
        if (VisibleAnchor() is { } saved)
            _vm.RememberPosition(new ChatsViewModel.ReadingPosition(saved.Message.Id, saved.Top,
                Math.Max(depth, _vm.Messages.Count - _vm.Messages.IndexOf(saved.Message)), selected?.Id,
                _vm.Messages[^1].Id, _newMessages));
    }

    private (MessageItemViewModel Message, double Top)? VisibleAnchor()
    {
        if (_vm is null || _vm.Messages.Count == 0) return null;
        if (_readingAnchor is { } saved && _vm.Messages.Contains(saved.Message)) return saved;
        // Off-screen rows have no container. Save the first visible message, including
        // the clipped part of the bubble, independent of estimated off-screen heights.
        int first = _vm.Messages.Count;
        double top = 0;
        foreach (var row in MessageList.GetRealizedContainers())
        {
            var index = MessageList.IndexFromContainer(row);
            if (index < 0 || index >= first || row.TranslatePoint(default, Scroller) is not { } point ||
                point.Y >= Scroller.Viewport.Height || point.Y + row.Bounds.Height <= 0) continue;
            first = index;
            top = point.Y;
        }
        return first < _vm.Messages.Count ? (_vm.Messages[first], top) : null;
    }

    private bool AtReadingPosition(MessageItemViewModel message, double y) =>
        MessageContainer(message) is { } row && row.TranslatePoint(default, Scroller) is { } p &&
        Math.Abs(p.Y - Math.Max(y, 1 - row.Bounds.Height)) <= 1;

    private void PlaceMessage(MessageItemViewModel message, double y, bool restoring = false)
    {
        int request = ++_scrollRequest;
        _readingAnchor = restoring ? (message, y) : null;
        if (restoring) _restoringRequest = request;
        else _openedAtDivider = false;
        _placingMessage = true;
        void Place()
        {
            if (request != _scrollRequest || (restoring && AtReadingPosition(message, y))) return;
            if (MessageContainer(message, realize: true) is not { } row) return;
            if (!restoring && row.Bounds.Height > Scroller.Viewport.Height)
                row = row.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("bubble")) ?? row;
            if (row.TranslatePoint(default, Scroller) is not { } point) return;
            var max = Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height);
            var top = restoring ? Math.Max(y, 1 - row.Bounds.Height)
                                : Math.Min(y, Math.Max(0, Scroller.Viewport.Height - row.Bounds.Height - 6));
            var target = Math.Clamp(Scroller.Offset.Y + point.Y - top, 0, max);
            Scroller.Offset = new Vector(Scroller.Offset.X, target);
        }
        Dispatcher.UIThread.Post(Place, _openedAtDivider ? DispatcherPriority.Render : DispatcherPriority.Background);
        Dispatcher.UIThread.Post(() =>
        {
            Place();
            if (restoring && request == _scrollRequest && _vm?.Messages.Contains(message) == true)
            {
                // ScrollIntoView estimates the unloaded rows. Measure and correct
                // the actual container before accepting the new reading position.
                for (int pass = 0; pass < 3; pass++)
                {
                    MessageList.UpdateLayout();
                    if (request != _scrollRequest || AtReadingPosition(message, y)) break;
                    Place();
                }
            }
            if (request == _restoringRequest) _restoringRequest = -1;
            FinishPlacement(request);
        }, DispatcherPriority.ContextIdle);
    }

    private void FinishPlacement(int request)
    {
        if (request != _scrollRequest) return;
        _placingMessage = false;
        if (_readingAnchor is { } anchor && _vm?.Messages.Contains(anchor.Message) != true)
            _readingAnchor = null;
        SetReadingDistance(Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y);
    }

    private void OnDividerPlaced(int arriving)
    {
        // A focus change can mark messages read without opening a new view.
        // In that case the live viewport is newer than any saved position.
        if (_stickToBottom) ScrollToDivider();
        else if (arriving > 0) OnMessagesAppended(false, arriving);
        // A long unread divider can already have been placed by the hidden
        // Home preload. Publish its position now that the viewport is open.
        else if (_openedAtDivider) _vm?.ReadFromDivider();
        else if (!_placingMessage) _vm?.SetFollowingLatest(false);
    }

    /// <summary>Scrolls so the "New messages" line sits near the top (or to the end if everything new fits).</summary>
    private void ScrollToDivider()
    {
        if (_vm is not { SearchMatch: null } chat) return;
        if (chat.Messages.FirstOrDefault(m => m.ShowNewDivider) is not { } start)
        {
            ScrollToEnd();
            return;
        }
        // An arrival can move the divider while the list is still measuring.
        // Keep the original message, and only resume reads if the end fits.
        _stickToBottom = false;
        _openedAtDivider = true;
        chat.ReadFromDivider();
        PlaceMessage(start, 56, restoring: true);
    }

    private Avalonia.Styling.Styles? _appearanceStyles;

    /// <summary>Applies the chat's bubble and text colours as view-local styles (overriding the app theme).</summary>
    private void ApplyAppearance()
    {
        if (_appearanceStyles is not null) Styles.Remove(_appearanceStyles);
        _appearanceStyles = null;
        var a = _vm?.Appearance;
        if (a is null) return;
        var st = new Avalonia.Styling.Styles();
        Avalonia.Styling.Selector Bubble(bool outgoing) => Avalonia.Styling.Selectors.Class(
            Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(Border)), "bubble"), outgoing ? "outgoing" : "incoming");
        void Add(Avalonia.Styling.Selector sel, params (AvaloniaProperty Prop, object? Value)[] setters)
        {
            var style = new Avalonia.Styling.Style { Selector = sel };
            foreach (var (prop, value) in setters) style.Setters.Add(new Avalonia.Styling.Setter(prop, value));
            st.Add(style);
        }
        if (a.IncomingBubble is { } ib)
            Add(Avalonia.Styling.Selectors.Not(Bubble(false), Avalonia.Styling.Selectors.Class(null, "mention")), (Border.BackgroundProperty, ib), (Border.BorderBrushProperty, ib));
        if (a.OutgoingBubble is { } ob)
            Add(Bubble(true), (Border.BackgroundProperty, ob));
        if (a.IncomingText is { } it)
        {
            Add(Avalonia.Styling.Selectors.Is(Avalonia.Styling.Selectors.Descendant(Bubble(false)), typeof(TextBlock)), (TextBlock.ForegroundProperty, it));
            Add(Avalonia.Styling.Selectors.Is(Avalonia.Styling.Selectors.Descendant(Bubble(false)), typeof(Controls.MessageText)), (TextBlock.ForegroundProperty, it), (Controls.MessageText.LinkBrushProperty, it));
            Add(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(Bubble(false)), typeof(PathIcon)), (PathIcon.ForegroundProperty, it));
        }
        if (a.OutgoingText is { } ot)
        {
            Add(Avalonia.Styling.Selectors.Is(Avalonia.Styling.Selectors.Descendant(Bubble(true)), typeof(TextBlock)), (TextBlock.ForegroundProperty, ot));
            Add(Avalonia.Styling.Selectors.Is(Avalonia.Styling.Selectors.Descendant(Bubble(true)), typeof(Controls.MessageText)), (TextBlock.ForegroundProperty, ot), (Controls.MessageText.LinkBrushProperty, ot));
            Add(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(Bubble(true)), typeof(PathIcon)), (PathIcon.ForegroundProperty, ot));
        }
        if (a.Background is not null || a.HasImage)
        {
            // The empty state is drawn directly on the custom background.
            var appBg = Application.Current?.TryGetResource("App.Background", Application.Current.ActualThemeVariant, out var bgr) == true && bgr is ISolidColorBrush abg
                ? abg.Color : Colors.White;
            var tone = a.ToneOver(appBg);
            var dark = ChatAppearance.Luminance(tone) < 0.42;
            var headText = new SolidColorBrush(dark ? Color.Parse("#F5F7FA") : Color.Parse("#101722"));
            var headSub = new SolidColorBrush(dark ? Color.Parse("#D5DBE3") : Color.Parse("#3F4A5A"));
            var empty = Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(StackPanel)), "emptystate");
            Add(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(empty), typeof(TextBlock)), (TextBlock.ForegroundProperty, headText));
            Add(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(empty), typeof(PathIcon)), (PathIcon.ForegroundProperty, headSub));

            // Keep sender names and delivery notes readable on top of a custom background.
            var pill = Application.Current?.TryGetResource("App.Surface", Application.Current.ActualThemeVariant, out var r) == true && r is ISolidColorBrush sb
                ? new SolidColorBrush(sb.Color, 0.88)
                : new SolidColorBrush(Colors.White, 0.88);
            Add(Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(TextBlock)), "sender"),
                (TextBlock.BackgroundProperty, pill), (TextBlock.PaddingProperty, new Thickness(7, 1)));
            Add(Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(Border)), "underpill"),
                (Border.BackgroundProperty, pill), (Border.PaddingProperty, new Thickness(7, 1)));
            // "New Messages" label on a pill so it reads on any background.
            Add(Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(
                    Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(Grid)), "newdivider")), typeof(Border)), "newlabel"),
                (Border.BackgroundProperty, pill));
            Add(Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(Avalonia.Styling.Selectors.Descendant(
                    Avalonia.Styling.Selectors.Class(Avalonia.Styling.Selectors.OfType(null, typeof(Grid)), "newdivider")), typeof(Border)), "newline"),
                (Visual.OpacityProperty, 0.9));
        }
        // An empty style collection still walks every visible bubble on attachment.
        if (st.Count == 0) return;
        _appearanceStyles = st;
        Styles.Add(st);
    }

    private void SetReadingDistance(double distance)
    {
        _stickToBottom = distance <= 1;
        // A foreground chat can be reading history. Publish actual changes in
        // position, not transient container measurements during restoration.
        _vm?.SetFollowingLatest(_stickToBottom);
        if (_stickToBottom)
        {
            _newMessages = 0;
            _openedAtDivider = false;
            _readingAnchor = null;
        }
        UpdateJump(distance);
    }

    private void UpdateJump(double distance)
    {
        // Even a partly clipped last bubble needs a way to catch up when
        // opening at unread. A small manual scroll should stay unobstructed.
        JumpButton.IsVisible = _newMessages > 0 || distance > (_openedAtDivider ? 1 : 120);
        if (_phoneLayout) ThreadAvatar.Opacity = JumpButton.IsVisible ? 0 : 1;
        if (!JumpButton.IsVisible) return;
        var compact = _phoneLayout || Scroller.Viewport.Height < 190;
        var label = _newMessages > 0 ? L.Plural(_newMessages, "{0} new message", "{0} new messages") : L.T("Jump to latest");
        JumpText.IsVisible = !compact || _newMessages > 0;
        var count = _phoneLayout && _newMessages > 99 ? "99+" : _newMessages.ToString();
        JumpText.Text = compact ? count : label;
        Avalonia.Automation.AutomationProperties.SetName(JumpButton, label);
        ToolTip.SetTip(JumpButton, label);
    }

    private void OnMessagesAppended(bool sentHere, int arriving)
    {
        if (_vm is { Finding: true, SearchMatch: not null } && !sentHere)
        {
            _stickToBottom = false;
            _newMessages += arriving;
            UpdateJump(Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y);
            return;
        }
        if (sentHere || _stickToBottom) ScrollToEnd();
        else
        {
            _newMessages += arriving;
            UpdateJump(Scroller.Extent.Height - Scroller.Viewport.Height - Scroller.Offset.Y);
        }
    }

    private int _pendingEnd = -1;
    private void ScrollToEnd()
    {
        if (_pendingEnd == _scrollRequest && _stickToBottom && !_placingMessage)
        {
            SetReadingDistance(0);
            return;
        }
        int request = ++_scrollRequest;
        _pendingEnd = request;
        _placingMessage = false;
        SetReadingDistance(0);
        void End() { if (request == _scrollRequest && _stickToBottom) Scroller.ScrollToEnd(); }
        Dispatcher.UIThread.Post(End, DispatcherPriority.Background);
        Dispatcher.UIThread.Post(() =>
        {
            if (_pendingEnd == request) _pendingEnd = -1;
            End();
        }, DispatcherPriority.ContextIdle);
    }

    internal void FocusComposer()
    {
        if (_vm?.Finding != true && Composer.IsEnabled && Composer.IsEffectivelyVisible)
        {
            Composer.Focus();
            Composer.CaretIndex = Composer.Text?.Length ?? 0;
        }
    }

    private void Composer_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        if (_vm.ShowMentions && _vm.MentionSuggestions.Count > 0 &&
            e.Key is Key.Up or Key.Down && e.KeyModifiers == KeyModifiers.None)
        {
            var count = _vm.MentionSuggestions.Count;
            _vm.MentionIndex = (Math.Max(0, _vm.MentionIndex) + (e.Key == Key.Up ? -1 : 1) + count) % count;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter)
        {
            var sendOnEnter = AppHost.Core.Settings.Current.SendOnEnter;
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (_vm.ShowMentions && _vm.MentionSuggestions.Count > 0 && !shift)
            {
                _vm.InsertMentionCommand.Execute(_vm.MentionSuggestions[Math.Clamp(_vm.MentionIndex, 0, _vm.MentionSuggestions.Count - 1)]);
                e.Handled = true;
                return;
            }
            if ((sendOnEnter && !shift) || (!sendOnEnter && ctrl))
            {
                _vm.SendCommand.Execute(null);
                e.Handled = true;
            }
        }
        else if (e.Key is Key.Up or Key.Down && !_vm.ShowMentions)
        {
            HistoryKeys.Handle(Composer, e, _vm.Recall);
        }
        else if (e.Key == Key.Tab && _vm.ShowMentions && _vm.MentionSuggestions.Count > 0)
        {
            _vm.InsertMentionCommand.Execute(_vm.MentionSuggestions[Math.Clamp(_vm.MentionIndex, 0, _vm.MentionSuggestions.Count - 1)]);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_vm.ShowMentions) _vm.ShowMentions = false;
            else if (_vm.ReplyingTo is not null) _vm.CancelReplyCommand.Execute(null);
            else return;
            e.Handled = true;
        }
    }

    private void BackToChats_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => this.FindAncestorOfType<ChatsView>()?.BackToList();

    private void JumpButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _vm?.CloseFind();
        _vm?.ClearSearchMatch();
        ScrollToEnd();
    }

    private void ToggleStamp(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MessageItemViewModel message }) return;
        e.Handled = true;
        if (!_stickToBottom) PreserveReading();
        message.ToggleDetails();
        if (_stickToBottom) ScrollToEnd();
    }

    private void MessageBody_OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Grid { DataContext: MessageItemViewModel item } || !item.Conversation.IsBeaconChannel) return;
        if (e.Handled) return;
        // Tapping the bubble opens the reception count. Tapping the sender starts a mention.
        // Let text selection, links, embedded maps and the reception button keep their own gestures.
        for (var source = e.Source as Visual; source is not null && source != sender; source = source.GetVisualParent())
        {
            if (source is Button or Controls.MapControl or Border { Cursor: not null }) return;
            if (source is Controls.MessageText text && (text.SelectionEnd != text.SelectionStart ||
                text.LinkAt(e.GetPosition(text)) != null)) return;
        }
        item.Conversation.OpenReceptionCommand.Execute(item);
    }

    private static T? FindContext<T>(StyledElement? start) where T : class
    {
        for (var e = start; e is not null; e = e.Parent ?? (e as Visual)?.GetVisualParent() as StyledElement)
            if (e.DataContext is T t) return t;
        return null;
    }

    private void ReactEmoji_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => React(sender as Button);

    private void EmojiButton_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => React(sender as Button);

    private void React(Button? button)
    {
        if (button?.Content is not string emoji) return;
        var message = FindContext<MessageItemViewModel>(button);
        message?.ReactCommand.Execute(emoji);
        CloseFlyouts(button);
    }

    private static void CloseFlyouts(Control start)
    {
        foreach (var popup in start.GetLogicalAncestors().OfType<Avalonia.Controls.Primitives.Popup>()) popup.Close();
        for (var e = start as StyledElement; e is not null; e = e.Parent)
            if (e is Button { Flyout: { } f }) f.Hide();
    }

    // "+" menu: emoji or a picture via MeshPic. Whatever is chosen goes in where the cursor was.
    private int _selStart, _selEnd;

    private void PlusFlyout_OnOpening(object? sender, EventArgs e)
    {
        PlusMenu.IsVisible = true;
        EmojiPanel.IsVisible = false;
        ContactPanel.IsVisible = false;
        PlusStatus.IsVisible = false;
        ShareMyInfoOption.IsEnabled = MyShareToken() is not null;
        RememberCaret();
    }

    private void RememberCaret()
    {
        var len = Composer.Text?.Length ?? 0;
        _selStart = Math.Clamp(Composer.SelectionStart, 0, len);
        _selEnd = Math.Clamp(Composer.SelectionEnd, 0, len);
        if (_selStart == _selEnd) _selStart = _selEnd = Math.Clamp(Composer.CaretIndex, 0, len);
    }

    // Build on demand, keeping quick replies out of the normal channel-switch path.
    // A tap only edits the draft. The usual Send button still checks the wire length.
    private void QuickFlyout_OnOpening(object? sender, EventArgs e)
    {
        QuickMenu.Children.Clear();
        if (_vm is not { CanPost: true } target || AppHost.Core.RadioId is not { } radio || AppHost.Core.Messages.ScreenLocked) return;
        RememberCaret();
        bool Valid() => _vm == target && target.CanPost && radio == AppHost.Core.RadioId && !AppHost.Core.Messages.ScreenLocked;
        Button InsertButton(string text, bool emoji)
        {
            var button = new Button
            {
                Content = new TextBlock { Text = text, FontSize = emoji ? 20 : 14, TextTrimming = TextTrimming.CharacterEllipsis },
                MinHeight = 48, Padding = new Thickness(emoji ? 0 : 10, 4),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = emoji ? Avalonia.Layout.HorizontalAlignment.Center : Avalonia.Layout.HorizontalAlignment.Left
            };
            button.Classes.Add(emoji ? "icon" : "row");
            button.Click += (_, _) =>
            {
                QuickButton.Flyout?.Hide();
                if (Valid()) InsertAtCaret(text, spaced: !emoji);
            };
            return button;
        }
        var emojis = new Avalonia.Controls.Primitives.UniformGrid { Columns = 5 };
        foreach (var emoji in target.QuickEmoji.Concat(new[] { "👍", "👋", "✅", "🙂", "❤️" }).Distinct().Take(5))
            emojis.Children.Add(InsertButton(emoji, true));
        QuickMenu.Children.Add(emojis);
        var lines = AppHost.Core.Db.GetQuickReplies(radio);
        foreach (var line in lines) QuickMenu.Children.Add(InsertButton(line, false));
        var edit = new Button
        {
            Content = "Edit quick replies", MinHeight = 48, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        edit.Click += async (_, _) =>
        {
            QuickButton.Flyout?.Hide();
            if (Valid()) await AppHost.Dialogs.ShowDialog(new QuickRepliesViewModel(radio, lines), "Quick replies", 440, 410);
        };
        QuickMenu.Children.Add(edit);
    }

    private void ShowEmojiPicker_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        PlusMenu.IsVisible = false;
        EmojiPanel.IsVisible = true;
    }

    private void BackToPlusMenu_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        PlusMenu.IsVisible = true;
        EmojiPanel.IsVisible = false;
        ContactPanel.IsVisible = false;
    }

    // Share options, like the iPhone app's "+" menu: location, a contact, or your own contact card.

    private void ShowPlusStatus(string text)
    {
        PlusStatus.Text = text;
        PlusStatus.IsVisible = true;
    }

    private async void ShareLocation_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var target = _vm;
        ShowPlusStatus(L.T("Getting your location…"));
        ShareLocationOption.IsEnabled = false;
        (double Lat, double Lon)? location = null;
        try
        {
            // This PC's location first (Windows location services), then the radio's position.
            if (AppHost.GetPcLocation is { } get)
            {
                try { location = await get().WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* timed out or not allowed */ }
            }
            if (location is null && AppHost.Core.SelfInfo is { } self && (self.Latitude != 0 || self.Longitude != 0)) location = (self.Latitude, self.Longitude);
        }
        finally { ShareLocationOption.IsEnabled = true; }
        if (target == null || target != _vm) return;
        if (location is not { } l)
        {
            ShowPlusStatus(AppHost.GetPcLocation is null
                ? L.T("Set your radio's position on the Radio page.")
                : L.T("No location yet: allow location for this PC (Windows Settings → Privacy & security → Location), or set your radio's position on the Radio page."));
            return;
        }
        PlusStatus.IsVisible = false;
        PlusButton.Flyout?.Hide();
        InsertAtCaret(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{l.Lat:0.000000}, {l.Lon:0.000000}"), spaced: true);
    }

    private static string? MyShareToken()
    {
        var core = AppHost.Core;
        var key = core?.SelfInfo?.PublicKey ?? core?.Radio?.PublicKey;
        var name = core?.SelfInfo?.Name ?? core?.Radio?.Name;
        return key is { Length: 32 } && !string.IsNullOrWhiteSpace(name)
            ? MC1.Core.Utilities.ContactShareUtilities.FormatShare(key, MeshCore.ContactType.Chat, name.Trim())
            : null;
    }

    private void ShareMyInfo_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (MyShareToken() is not { } token)
        {
            ShowPlusStatus(L.T("Connect your radio first — your contact card comes from it."));
            return;
        }
        PlusButton.Flyout?.Hide();
        InsertAtCaret(token, spaced: true);
    }

    private List<ShareContactItem> _shareContacts = [];

    private void ShowContactPicker_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var core = AppHost.Core;
        var hashSize = (core.Capabilities?.PathHashMode ?? 0) + 1;
        _shareContacts = core.Contacts.GetAll()
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .OrderBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(c => ShareContactItem.From(c, hashSize))
            .ToList();
        PlusMenu.IsVisible = false;
        EmojiPanel.IsVisible = false;
        ContactPanel.IsVisible = true;
        ContactSearch.Text = "";
        FilterShareContacts();
        Dispatcher.UIThread.Post(() =>
        {
            if (PlusButton.Flyout?.IsOpen == true && ContactSearch.IsEffectivelyVisible) ContactSearch.Focus();
        }, DispatcherPriority.Background);
    }

    private void ContactSearch_OnTextChanged(object? sender, TextChangedEventArgs e) => FilterShareContacts();

    private void FilterShareContacts()
    {
        var q = ContactSearch.Text?.Trim().ToUpperInvariant() ?? "";
        var list = q.Length == 0 ? _shareContacts : _shareContacts.Where(i => i.Search.Contains(q, StringComparison.Ordinal)).ToList();
        ContactList.ItemsSource = list;
        ContactEmpty.Text = _shareContacts.Count == 0 ? L.T("No contacts yet.") : L.T("No contacts match.");
        ContactEmpty.IsVisible = list.Count == 0;
    }

    private void ShareContact_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ShareContactItem item }) return;
        PlusButton.Flyout?.Hide();
        InsertAtCaret(item.Token, spaced: true);
    }

    private void ComposerEmoji_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Content: string emoji }) InsertAtCaret(emoji, keepFocusInFlyout: true);
    }

    private async void OpenMeshPic_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var target = _vm;
        PlusButton.Flyout?.Hide();
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var link = await MeshPicWindow.PickAsync(owner);
        if (target == null || target != _vm) return;
        if (!string.IsNullOrWhiteSpace(link)) InsertAtCaret(Services.MeshPicLinks.Normalize(link));
        else FocusComposer();
    }

    /// <summary>Inserts text at the remembered caret/selection of the message box.</summary>
    public void InsertAtCaret(string text, bool keepFocusInFlyout = false, bool? spaced = null)
    {
        var (value, caret) = Services.MeshPicLinks.InsertAt(Composer.Text ?? "", _selStart, _selEnd, text, spaced);
        Composer.Text = value;
        _selStart = _selEnd = caret;
        Composer.CaretIndex = caret;
        if (keepFocusInFlyout) return;
        var target = _vm;
        Dispatcher.UIThread.Post(() =>
        {
            if (target != _vm || !Composer.IsEffectivelyVisible) return;
            Composer.Focus();
            Composer.CaretIndex = caret;
        }, DispatcherPriority.Background);
    }

    private void LinkPreview_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: MessageItemViewModel { FirstUrl: { } url } }) AppHost.Dialogs.OpenUrl(url);
    }

    private void MapPreview_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: MessageItemViewModel { MapUri: { } uri } m }) m.Conversation.ShowOnMapCommand.Execute(uri);
    }

    private void MessageOwner_OnDetached(object? sender, VisualTreeAttachmentEventArgs e) =>
        MessageOwner_OnChanged(sender, e);

    // Recycling can replace a message without detaching its controls.
    private void MessageOwner_OnChanged(object? sender, EventArgs e)
    {
        // Desktop can lay out the saved chat on Home. Defer external links and
        // inline media until the user actually opens the thread.
        if (e is not VisualTreeAttachmentEventArgs && AppHost.Main?.IsChatsShown != false &&
            sender is Grid { DataContext: MessageItemViewModel row })
            row.PrepareForDisplay();
        if (sender is Grid { ContextMenu: { IsOpen: true } menu }) menu.Close();
        if (sender is Button { Flyout: { IsOpen: true } flyout }) flyout.Hide();
    }

    private void MessageRow_OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Handled || sender is not Grid { DataContext: MessageItemViewModel message, ContextMenu: null } row ||
            Resources["MessageMenuTemplate"] is not IDataTemplate template || template.Build(message) is not ContextMenu menu) return;

        var react = menu.Items.OfType<MenuItem>().Single(i => i.Tag is "react");
        foreach (var emoji in message.Conversation.QuickEmoji)
            react.Items.Add(new MenuItem { Header = emoji, Command = message.ReactCommand, CommandParameter = emoji, FontSize = 16 });

        // Match Avalonia's context request placement, including keyboard invocation.
        row.ContextMenu = menu;
        menu.PlacementTarget = e.Source as Control ?? row;
        if (!e.TryGetPosition(null, out _)) menu.Placement = PlacementMode.Bottom;
        menu.Closed += OnClosed;
        e.Handled = true;
        menu.Open(row);

        void OnClosed(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            menu.Closed -= OnClosed;
            foreach (var item in react.Items.OfType<MenuItem>()) item.Command = null;
            menu.PlacementTarget = null;
            row.ContextMenu = null;
        }
    }
}
