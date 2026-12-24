using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ConversationView
{
    private bool _savingFindOrigin;
    private IPointer? _touch;
    private Point _touchStart;
    private Grid? _touchBody;
    private MessageItemViewModel? _touchItem;
    private TranslateTransform? _slide;
    private PathIcon? _swipeHint;
    private long _pressedAt;

    private void InitializeChatInput()
    {
        FindBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (_vm?.Finding != true) return;
            if (e.Key == Key.Enter)
            {
                if (_vm.CanStep) _vm.StepFind(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _vm.CloseFind();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerPressedEvent, BeginTouch, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerMovedEvent, MoveTouch, RoutingStrategies.Tunnel);
        Scroller.AddHandler(PointerReleasedEvent, EndTouch, RoutingStrategies.Tunnel, handledEventsToo: true);
        Scroller.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == _touch && e.Source == Scroller) ResetTouch();
        };
    }

    internal void FocusFind()
    {
        if (_vm?.Finding != true || !FindBox.IsEffectivelyVisible) return;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void ToggleFindBar()
    {
        if (_vm?.Finding == true)
        {
            // Capture once, before navigating or expanding the virtualized window.
            // Leaving the page during a search must not overwrite this bookmark.
            _savingFindOrigin = true;
            try { RememberPosition(); }
            finally { _savingFindOrigin = false; }
            Dispatcher.UIThread.Post(FocusFind, DispatcherPriority.Background);
        }
        else
        {
            if (_vm?.ReadingPosition is { Id: not null }) RestoreReading();
            else ScrollToEnd();
            if (!_phoneLayout) FocusComposer();
        }
    }

    // Lock only a deliberate horizontal movement. Vertical scrolling, long-press
    // selection, links, media previews and nested controls retain their gestures.
    private void BeginTouch(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch) return;
        if (_touch != null) { ResetTouch(); return; }
        for (var target = e.Source as Visual; target != null && target != Scroller; target = target.GetVisualParent())
        {
            if (target is Button or Controls.MapControl or Border { Cursor: not null }) return;
            if (target is Controls.MessageText text && (text.SelectionEnd != text.SelectionStart ||
                text.LinkAt(e.GetPosition(text)) != null)) return;
            if (target is not Grid { DataContext: MessageItemViewModel item } body || !body.Classes.Contains("messageBody")) continue;
            _touch = e.Pointer;
            _touchBody = body;
            _touchItem = item;
            _touchStart = e.GetPosition(Scroller);
            _pressedAt = Environment.TickCount64;
            return;
        }
    }

    internal static bool HorizontalTouch(Vector delta) =>
        Math.Abs(delta.X) >= 16 && Math.Abs(delta.X) >= 2 * Math.Abs(delta.Y);

    internal static bool CompletedSwipe(Vector delta) =>
        HorizontalTouch(delta) && Math.Abs(delta.X) >= 62 && Math.Abs(delta.Y) < 40;

    private void MoveTouch(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _touch || _touchBody == null) return;
        var delta = e.GetPosition(Scroller) - _touchStart;
        if (_slide == null)
        {
            if (Environment.TickCount64 - _pressedAt > 420 || Math.Abs(delta.Y) > 12 || _touchBody.DataContext != _touchItem)
            {
                ResetTouch();
                return;
            }
            if (!HorizontalTouch(delta) || delta.X > 0 && _vm?.CanPost != true) return;
            e.Pointer.Capture(Scroller);
            if (_touchBody == null) return;
            _touchBody.RenderTransform = _slide = new TranslateTransform();
        }
        _slide.X = Math.Clamp(delta.X * .55, -44, 44);
        // Add feedback only while dragging, without a second control in every virtualized row.
        if (_touchBody.Parent is Grid row)
        {
            if (_swipeHint == null)
            {
                _swipeHint = new PathIcon { Width = 18, Height = 18, Margin = new Thickness(5, 0), IsHitTestVisible = false };
                row.Children.Insert(0, _swipeHint);
            }
            var side = delta.X > 0 ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Right;
            if (_swipeHint.HorizontalAlignment != side)
            {
                _swipeHint.HorizontalAlignment = side;
                if (this.TryFindResource(delta.X > 0 ? "Icon.Reply" : "Icon.InformationOutline", ActualThemeVariant, out var icon))
                    _swipeHint.Data = icon as Geometry;
            }
            _swipeHint.Opacity = CompletedSwipe(delta) ? 1 : Math.Clamp((Math.Abs(_slide.X) - 14) / 40, 0, .5);
        }
        e.Handled = true;
    }

    private void EndTouch(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _touch) return;
        var delta = e.GetPosition(Scroller) - _touchStart;
        var item = _touchItem;
        var claimed = _slide != null;
        var valid = claimed && CompletedSwipe(delta) && item == _touchBody?.DataContext;
        ResetTouch();
        if (!claimed) return;
        e.Handled = true;
        if (!valid || item == null || _vm == null || item.Conversation != _vm) return;
        if (delta.X < 0) _vm.ShowDetailsCommand.Execute(item);
        else if (_vm.CanPost) _vm.ReplyCommand.Execute(item);
    }

    private void ResetTouch()
    {
        if (_touchBody != null && _slide != null) _touchBody.RenderTransform = null;
        if (_swipeHint?.Parent is Grid row) row.Children.Remove(_swipeHint);
        _swipeHint = null;
        _slide = null;
        _touch = null;
        _touchItem = null;
        _touchBody = null;
    }
}
