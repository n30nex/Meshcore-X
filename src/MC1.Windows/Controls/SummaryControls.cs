using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace MC1.Windows.Controls;

// Windows UIA synchronously dispatches every raw tree navigation to the UI thread.
// Expose a labelled, purely presentational template as one unit. Never wrap interactive
// descendants here. The enclosing list item retains selection, focus and scrolling.
public sealed class SummaryGrid : Grid
{
    protected override Type StyleKeyOverride => typeof(Grid);
    protected override AutomationPeer OnCreateAutomationPeer() => new SummaryPeer(this);

    private sealed class SummaryPeer(SummaryGrid owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => null;
    }
}

// Keep the native button peer (including Invoke) and the live accessible name,
// without separate navigation stops for its template, icon, halo and caption.
public sealed class SummaryButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    protected override AutomationPeer OnCreateAutomationPeer() => new SummaryPeer(this);

    private sealed class SummaryPeer(SummaryButton owner) : ButtonAutomationPeer(owner)
    {
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => null;
    }
}

// Keep native text editing (value, placeholder, keyboard focus) and expose
// nested actions such as Clear search without all the template containers.
public sealed class SummaryTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    protected override AutomationPeer OnCreateAutomationPeer() => new EditPeer(this);

    private sealed class EditPeer(SummaryTextBox owner) : TextBoxAutomationPeer(owner)
    {
        private LayoutChildren? _layouts;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            (_layouts ??= new(InvalidateChildren)).Project(base.GetChildrenCore());
    }
}

// ItemsControl still provides its list role and scroll provider. Only the
// presentational wrappers between it and the real items are skipped.
public class LayoutItemsControl : ItemsControl
{
    protected override Type StyleKeyOverride => typeof(ItemsControl);
    protected override AutomationPeer OnCreateAutomationPeer() => new ItemsPeer(this);

    private sealed class ItemsPeer(LayoutItemsControl owner) : ItemsControlAutomationPeer(owner)
    {
        private LayoutChildren? _layouts;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            (_layouts ??= new(InvalidateChildren)).Project(base.GetChildrenCore());
    }
}

// The outer scroller keeps its native scrolling provider and its scrollbar.
public sealed class LayoutScrollViewer : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);
    protected override AutomationPeer OnCreateAutomationPeer() => new ScrollPeer(this);

    private sealed class ScrollPeer(LayoutScrollViewer owner) : ScrollViewerAutomationPeer(owner)
    {
        private LayoutChildren? _layouts;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            (_layouts ??= new(InvalidateChildren)).Project(base.GetChildrenCore());
    }
}

// Only opt in rows whose entire template is a label. Use a distinct recycle
// key so an actionable section header never inherits a label-only peer.
public interface ISummaryRow
{
    string AccessibleName { get; }
}

public sealed class SummaryListBox : ListBox
{
    protected override Type StyleKeyOverride => typeof(ListBox);
    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    private sealed class ListPeer(SummaryListBox owner) : SelectingItemsControlAutomationPeer(owner)
    {
        private LayoutChildren? _layouts;
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
            (_layouts ??= new(InvalidateChildren)).Project(base.GetChildrenCore());
    }

    // For the localized chat filters, whose entire template is a TextBlock.
    public bool TextOnlyItems { get; set; }

    protected override bool NeedsContainerOverride(object? item, int index, out object? recycleKey)
    {
        if (!TextOnlyItems && item is not ISummaryRow) return base.NeedsContainerOverride(item, index, out recycleKey);
        recycleKey = typeof(LabelRow);
        return true;
    }

    protected override Control CreateContainerForItemOverride(object? item, int index, object? recycleKey) =>
        Equals(recycleKey, typeof(LabelRow)) ? new LabelRow() : base.CreateContainerForItemOverride(item, index, recycleKey);

    private sealed class LabelRow : ListBoxItem
    {
        protected override Type StyleKeyOverride => typeof(ListBoxItem);
        protected override AutomationPeer OnCreateAutomationPeer() => new LabelPeer(this);
    }

    private sealed class LabelPeer(LabelRow owner) : ListItemAutomationPeer(owner)
    {
        protected override string? GetNameCore() =>
            Owner.Content is ISummaryRow row ? row.AccessibleName :
            Owner.Presenter?.Child is TextBlock label ? label.Text : base.GetNameCore();
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => null;
    }
}

// Windows clients walk the raw tree one cross-thread request at a time. Let
// them reach a message, its links and actions without a stop at every layout
// wrapper. Unlike SummaryGrid these groups retain their interactive children.
public sealed class LayoutGrid : Grid
{
    protected override Type StyleKeyOverride => typeof(Grid);
    protected override AutomationPeer OnCreateAutomationPeer() => new LayoutPeer(this);
}

public sealed class LayoutStackPanel : StackPanel
{
    protected override Type StyleKeyOverride => typeof(StackPanel);
    protected override AutomationPeer OnCreateAutomationPeer() => new LayoutPeer(this);
}

internal sealed class LayoutPeer(Control owner) : ControlAutomationPeer(owner)
{
    private LayoutChildren? _layouts;

    protected override bool IsControlElementCore() => false;
    protected override bool IsContentElementCore() => false;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() =>
        (_layouts ??= new(InvalidateChildren)).Project(base.GetChildrenCore());
}

internal sealed class LayoutChildren(Action invalidate)
{
    private readonly List<AutomationPeer> _layouts = [];

    internal IReadOnlyList<AutomationPeer>? Project(IReadOnlyList<AutomationPeer>? children)
    {
        Unsubscribe();
        if (children == null) return null;
        var result = new List<AutomationPeer>();
        Visit(children, result);
        return result;
    }

    private void Visit(IReadOnlyList<AutomationPeer> children, List<AutomationPeer> result)
    {
        foreach (var child in children)
        {
            // A bare path icon is only geometry. Keep labelled or annotated
            // icons, including delivery state, discoverable in the raw tree.
            if (child is ControlAutomationPeer { Owner: PathIcon { Focusable: false } icon } &&
                string.IsNullOrEmpty(AutomationProperties.GetName(icon)) &&
                string.IsNullOrEmpty(AutomationProperties.GetHelpText(icon)) &&
                ToolTip.GetTip(icon) is null) continue;
            if (child is ControlAutomationPeer { Owner: { Focusable: false } control } &&
                child is not LayoutPeer && IsLayout(control) && !child.IsControlElement() &&
                string.IsNullOrEmpty(AutomationProperties.GetName(control)) &&
                string.IsNullOrEmpty(AutomationProperties.GetHelpText(control)))
            {
                // Use the normal peer cache so parent navigation stays consistent
                // even when keyboard focus starts inside a recycled row.
                _layouts.Add(child);
                child.ChildrenChanged += LayoutChanged;
                Visit(child.GetChildren(), result);
            }
            else result.Add(child);
        }
    }

    private static bool IsLayout(Control c) =>
        c is Panel or Border or ContentPresenter or ItemsPresenter or ScrollContentPresenter
            or ScrollViewer or DataValidationErrors || c.GetType() == typeof(ContentControl);

    private void LayoutChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        invalidate();
    }

    private void Unsubscribe()
    {
        foreach (var layout in _layouts) layout.ChildrenChanged -= LayoutChanged;
        _layouts.Clear();
    }
}
