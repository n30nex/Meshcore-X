using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

internal static class HistoryKeys
{
    internal static void Handle(TextBox box, KeyEventArgs e, Func<bool, int, InputEntry?> recall)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down) ||
            box.SelectionStart != box.SelectionEnd || box.IsReadOnly) return;
        var older = e.Key == Key.Up;
        var caret = box.CaretIndex;
        var text = box.Text ?? "";
        // Let the editor move between real and visually wrapped lines.
        if (box.AcceptsReturn)
        {
            var position = Math.Clamp(caret, 0, text.Length);
            if ((older ? text.AsSpan(0, position) : text.AsSpan(position)).IndexOfAny('\r', '\n') >= 0) return;
            var layout = box.FindDescendantOfType<TextPresenter>()?.TextLayout;
            if (layout is { TextLines.Count: > 1 })
            {
                var line = layout.GetLineIndexFromCharacterIndex(position, false);
                if (line != (older ? 0 : layout.TextLines.Count - 1)) return;
            }
        }
        if (recall(older, caret) is not { } entry) return;
        box.SelectionStart = box.SelectionEnd = box.CaretIndex = entry.Caret;
        e.Handled = true;
    }
}
