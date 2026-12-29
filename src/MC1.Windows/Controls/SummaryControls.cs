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

// Windows clients walk the raw tree one cross-thread request at a time. Let
// them reach a message, its links and actions without a stop at every layout
// wrapper. Unlike SummaryGrid these groups retain their interactive children.
public sealed class LayoutGrid : Grid
{
    protected override Type StyleKeyOverride => typeof(Grid);
    protected override AutomationPeer OnCreateAutomationPeer() => new LayoutPeer(this);
}

internal sealed class LayoutPeer(Control owner) : ControlAutomationPeer(owner)
{
    private readonly List<AutomationPeer> _layouts = [];

    protected override bool IsControlElementCore() => false;
    protected override bool IsContentElementCore() => false;

    protected override IReadOnlyList<AutomationPeer>? GetChildrenCore()
    {
        Unsubscribe();
        if (base.GetChildrenCore() is not { } children) return null;
        var result = new List<AutomationPeer>();
        Visit(children, result);
        return result;
    }

    private void Visit(IReadOnlyList<AutomationPeer> children, List<AutomationPeer> result)
    {
        foreach (var child in children)
        {
            if (child is ControlAutomationPeer { Owner: { Focusable: false } control } &&
                child is not LayoutPeer && IsLayout(control) && !child.IsControlElement() &&
                string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(control)))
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
        c is Panel or Border or ContentPresenter || c.GetType() == typeof(ContentControl);

    private void LayoutChanged(object? sender, EventArgs e)
    {
        Unsubscribe();
        InvalidateChildren();
    }

    private void Unsubscribe()
    {
        foreach (var layout in _layouts) layout.ChildrenChanged -= LayoutChanged;
        _layouts.Clear();
    }
}
