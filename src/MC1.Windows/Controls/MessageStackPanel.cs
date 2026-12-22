using Avalonia;
using Avalonia.Controls;

namespace MC1.Windows.Controls;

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
