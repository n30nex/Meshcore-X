using Avalonia.Automation.Peers;
using Avalonia.Controls;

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
