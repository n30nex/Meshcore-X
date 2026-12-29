using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ConversationView
{
    private IPointer? _sheetTouch;
    private double _sheetStart;
    private readonly TranslateTransform _sheetOffset = new();

    private void MentionSender_OnTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not TextBlock { DataContext: MessageItemViewModel item } ||
            _vm is not { CanPost: true } chat || item.Conversation != chat || !item.CanShowSender) return;
        e.Handled = true;
        chat.MentionSenderCommand.Execute(item);
    }

    private void QuickReaction_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_vm?.InspectedMessage is not { } item || sender is not Button { Content: string emoji }) return;
        var command = _vm.ReactCommand;
        var reaction = new ReactionRequest(item, emoji);
        if (command.CanExecute(reaction)) command.Execute(reaction);
    }

    private void PacketReply_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is not { InspectedMessage: { } item, CanPost: true } chat) return;
        chat.CloseInspectionCommand.Execute(null);
        chat.ReplyCommand.Execute(item);
    }

    private void ArrangeSheet(bool overlay, bool newSelection)
    {
        var sheet = overlay && _phoneLayout && Workspace.Bounds.Height >= 440;
        var wasSheet = SheetHandle.IsVisible;
        if (!sheet || newSelection) ResetDrag();
        SheetHandle.IsVisible = SheetScrim.IsVisible = sheet;
        Inspector.Margin = sheet ? new Thickness(0, SheetScrim.Height, 0, 0) : default;
        // Clip the glass behind the sheet so message text cannot bleed through.
        ThreadCanvas.Clip = sheet ? new RectangleGeometry(new Rect(0, 0, Workspace.Bounds.Width, SheetScrim.Height)) : null;
        ThreadCanvas.Opacity = sheet ? .45 : overlay ? 0 : 1;
        Inspector.RenderTransform = sheet ? _sheetOffset : null;
        if (!sheet)
        {
            Inspector.Transitions = null;
            Inspector.Opacity = 1;
        }
        else if ((!wasSheet || newSelection) && (AppHost.SystemAnimationsEnabled?.Invoke() ?? true))
        {
            Inspector.Transitions = null;
            Inspector.Opacity = .76;
            Inspector.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(145) }
            };
            Inspector.Opacity = 1;
        }
    }

    private void SheetScrim_OnTapped(object? sender, TappedEventArgs e)
    {
        if (!SheetScrim.IsVisible) return;
        _vm?.CloseInspectionCommand.Execute(null);
        e.Handled = true;
    }

    private void SheetHandle_OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_sheetTouch != null || !SheetHandle.IsVisible || !e.GetCurrentPoint(SheetHandle).Properties.IsLeftButtonPressed) return;
        _sheetStart = e.GetPosition(Workspace).Y;
        _sheetTouch = e.Pointer;
        e.Pointer.Capture(SheetHandle);
        e.Handled = true;
    }

    private void SheetHandle_OnMoved(object? sender, PointerEventArgs e)
    {
        if (_sheetTouch != e.Pointer) return;
        _sheetOffset.Y = Math.Clamp(e.GetPosition(Workspace).Y - _sheetStart, 0, 150);
        e.Handled = true;
    }

    private void SheetHandle_OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_sheetTouch != e.Pointer) return;
        bool dismiss = e.GetPosition(Workspace).Y - _sheetStart >= 68;
        ResetDrag();
        if (dismiss) _vm?.CloseInspectionCommand.Execute(null);
        e.Handled = true;
    }

    private void SheetHandle_OnLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (e.Pointer == _sheetTouch) ResetDrag();
    }

    private void ResetDrag()
    {
        var pointer = _sheetTouch;
        _sheetTouch = null;
        if (pointer?.Captured == SheetHandle) pointer?.Capture(null);
        _sheetOffset.Y = 0;
    }
}
