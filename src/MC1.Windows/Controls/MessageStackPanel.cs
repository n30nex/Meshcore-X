using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace MC1.Windows.Controls;

// Avalonia recycles containers when a channel changes. Keep the visual tree
// of each realized bubble too. No off-screen conversation is retained.
public sealed class MessageRows : ItemsControl
{
    private readonly HashSet<Control> _recycled = [];
    private bool _clearQueued;

    protected override Type StyleKeyOverride => typeof(ItemsControl);

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new Border();

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        var row = (Border)container;
        row.DataContext = item;
        if (row.Child is not { } content)
        {
            content = ItemTemplate!.Build(item)!;
            content.DataContext = item;
            row.Child = content;
            return;
        }
        _recycled.Remove(content);
        content.DataContext = item;
    }

    protected override void ClearContainerForItemOverride(Control container)
    {
        container.DataContext = null;
        if (container is not Border { Child: { } content }) return;
        // On a source change the virtualizer clears a whole viewport, then
        // immediately reuses most of it. Rebind those templates directly to
        // the next message, avoiding a full intermediate bind through null.
        // Release unused templates after layout and before the next input,
        // even if the list was hidden or emptied during the switch.
        _recycled.Add(content);
        if (_clearQueued) return;
        _clearQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _clearQueued = false;
            foreach (var unused in _recycled) unused.DataContext = null;
            _recycled.Clear();
        }, DispatcherPriority.Loaded);
    }
}

// Jump from a short channel to a long one without first preparing messages
// under the old scroll offset. Normal virtualization handles the actual rows.
public sealed class MessageStackPanel : VirtualizingStackPanel
{
    private double _estimate;
    private double _stride;

    internal void Prime(ScrollViewer scroll, int count, int anchor)
    {
        if (_estimate > 0 || _stride <= 0) return;
        _estimate = _stride * count;
        try
        {
            InvalidateMeasure();
            UpdateLayout();
            if (anchor < 0) scroll.ScrollToEnd();
            else scroll.Offset = new Vector(0, _stride * anchor);
            UpdateLayout();
        }
        finally
        {
            _estimate = 0;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_estimate > 0) return new Size(0, _estimate);
        // Sample the rows going into measure, before their replacements
        // change the height estimate for off-screen items.
        if (ItemsControl is { } list)
        {
            double total = 0;
            int count = 0;
            foreach (var row in list.GetRealizedContainers())
            {
                if (!row.IsMeasureValid) continue;
                total += row.DesiredSize.Height;
                count++;
            }
            if (total > 0) _stride = total / count;
        }
        return base.MeasureOverride(availableSize);
    }
}
