using System.Collections.Specialized;
using MC1.Windows.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Threading;

namespace MC1.Windows.Controls;

// Avalonia recycles containers when a channel changes. Keep the visual tree
// of each realized bubble too. No off-screen conversation is retained.
public sealed class MessageRows : LayoutItemsControl
{
    private readonly HashSet<Control> _recycled = [];
    private bool _clearQueued;
    private Stack<Control>? _firstRows;
    internal int PreparedRowCount => _firstRows?.Count ?? 0;

    // The template is content-independent. Bind it only when the virtualizer
    // asks for an actual row, then let normal container recycling take over.
    internal void PrepareEmptyRow()
    {
        if (ItemsSource == null && ItemTemplate?.Build(null) is { } child)
            (_firstRows ??= new()).Push(child);
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        new MessageContainer();

    private sealed class MessageContainer : Border
    {
        protected override Type StyleKeyOverride => typeof(Border);
        protected override AutomationPeer OnCreateAutomationPeer() => new LayoutPeer(this);
    }

    protected override void PrepareContainerForItemOverride(Control container, object? item, int index)
    {
        var row = (Border)container;
        row.DataContext = item;
        if (row.Child is not { } content)
        {
            if (_firstRows?.TryPop(out var ready) == true)
            {
                content = ready;
                if (_firstRows.Count == 0) _firstRows = null;
            }
            else content = ItemTemplate!.Build(item)!;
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

    private bool _tailRebound;

    // A channel switch normally replaces the whole list, detaching every bubble
    // and rebuilding its styles. When both windows follow the latest message,
    // shift the virtualizer's indices at the head and rebind just the visible tail.
    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        // ItemCollection publishes the old window's removal followed by the new
        // window's addition. The new source is already available during removal.
        if (_tailRebound)
        {
            _tailRebound = false;
            if (e is { Action: NotifyCollectionChangedAction.Add, NewStartingIndex: 0 } &&
                e.NewItems?.Count == items.Count) return;
        }
        if (e is { Action: NotifyCollectionChangedAction.Remove, OldStartingIndex: 0 } &&
            TryRebindTail(items, e.OldItems!.Count))
        {
            _tailRebound = true;
            return;
        }
        base.OnItemsChanged(items, e);
    }

    private bool TryRebindTail(IReadOnlyList<object?> items, int oldCount)
    {
        // A docked packet can save a reading anchor even at the tail.
        // Reuse that page only if it will contain the saved row.
        if (ItemsControl is not MessageRows rows || FirstRealizedIndex < 0 ||
            rows.GetRealizedContainers().LastOrDefault()?.DataContext is not MessageItemViewModel last ||
            items.Count == 0 || items[^1] is not MessageItemViewModel next ||
            next.Conversation is not { SearchMatch: null, HasNewDivider: false } chat ||
            last.Conversation == chat || rows.ItemsSource != chat.Messages) return false;

        var previous = last.Conversation.Messages;
        if (previous.Count != oldCount || LastRealizedIndex != previous.Count - 1 || previous[^1] != last ||
            items.Count <= LastRealizedIndex - FirstRealizedIndex || previous.Count > 500 || items.Count > 500)
            return false;
        var delta = items.Count - previous.Count;
        if (chat.ReadingPosition?.Id is { } id &&
            !items.Skip(FirstRealizedIndex + delta).Any(m => m is MessageItemViewModel row && row.Id == id))
            return false;
        if (delta > 0)
            base.OnItemsChanged(items, new(NotifyCollectionChangedAction.Add, items.Take(delta).ToArray(), 0));
        else if (delta < 0)
            base.OnItemsChanged(items, new(NotifyCollectionChangedAction.Remove, previous.Take(-delta).ToArray(), 0));

        for (int i = FirstRealizedIndex; i >= 0 && i <= LastRealizedIndex; i++)
        {
            if (rows.ContainerFromIndex(i) is not { } row) continue;
            var item = items[i];
            var generator = rows.ItemContainerGenerator;
            generator.ClearItemContainer(row);
            generator.PrepareItemContainer(row, item, i);
            generator.ItemContainerPrepared(row, item, i);
        }
        InvalidateMeasure();
        return true;
    }

    // Give the scroll viewer a real extent before the first arrange. Otherwise
    // it binds row zero, an estimated middle page, and finally the requested page.
    internal void StartAt(ScrollViewer scroll, int count, int anchor)
    {
        if (FirstRealizedIndex >= 0 || _stride <= 0 || _estimate > 0 || count < 24 || anchor is >= 0 and < 12) return;
        _estimate = _stride * count;
        var source = ItemsControl?.ItemsSource;
        InvalidateMeasure();
        Dispatcher.UIThread.Post(() =>
        {
            _estimate = 0;
            InvalidateMeasure();
            if (source == null || source != ItemsControl?.ItemsSource || ItemsControl.ItemCount != count ||
                !scroll.IsEffectivelyVisible || scroll.Viewport.Height <= 0) return;
            if (anchor < 0) scroll.ScrollToEnd();
            else scroll.Offset = new Vector(0, _stride * anchor);
        }, DispatcherPriority.Loaded);
    }

    internal void Prime(ScrollViewer scroll, int count, int anchor)
    {
        if (_estimate > 0 || _stride <= 0) return;
        _estimate = _stride * count;
        try
        {
            InvalidateMeasure();
            UpdateLayout();
            // Layout has now applied the new bindings. Match the virtualizer's
            // estimate to the new heights before choosing the first visible row.
            if (anchor < 0 && LastRealizedIndex == count - 1 && FirstRealizedIndex >= 0 &&
                ItemsControl is { } rows && Bounds.Width > 0)
            {
                double height = 0;
                int visible = 0;
                var available = new Size(Bounds.Width, double.PositiveInfinity);
                foreach (var row in rows.GetRealizedContainers())
                {
                    row.Measure(available);
                    height += row.DesiredSize.Height;
                    visible++;
                }
                if (height > 0)
                {
                    _stride = height / visible;
                    _estimate = _stride * FirstRealizedIndex + scroll.Viewport.Height;
                    InvalidateMeasure();
                    UpdateLayout();
                }
            }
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

    // Priming only publishes an estimated extent. Rebound rows are waiting
    // for the real measure pass and must not be arranged against that estimate.
    protected override Size ArrangeOverride(Size finalSize) =>
        _estimate > 0 ? finalSize : base.ArrangeOverride(finalSize);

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
