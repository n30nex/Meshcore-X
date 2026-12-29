using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.Controls;

internal static class SummaryChecks
{
    public static void Run(Window window, Action<bool, string> check)
    {
        // Query the children before and after a template replacement. A stale
        // flattened result would leave a removed button or lose the next one.
        var first = new Button();
        var second = new Button();
        var wrap = new Border { Child = first };
        var group = new LayoutGrid { Children = { new StackPanel { Children = { wrap } } } };
        var peer = ControlAutomationPeer.CreatePeerForElement(group);
        bool Only(Button button) =>
            peer.GetChildren() is [ControlAutomationPeer child] && child.Owner == button &&
            child.GetParent() == peer && child.GetProvider<IInvokeProvider>() != null;
        check(Only(first), "Layout navigation reaches an actionable control with a consistent parent");
        wrap.Child = second;
        check(Only(second), "Recycling a message replaces its automation children");
        wrap.IsVisible = false;
        check(peer.GetChildren().Count == 0, "Hidden message actions disappear from automation");
        wrap.IsVisible = true;
        check(Only(second), "Restored message actions return to automation");

        var labels = window.GetVisualDescendants().OfType<Control>()
            .Where(c => c.IsEffectivelyVisible && c is SummaryGrid or SummaryButton).ToArray();
        var peers = labels.Select(ControlAutomationPeer.CreatePeerForElement).ToArray();
        check(labels.Length > 0 && peers.All(p => !string.IsNullOrWhiteSpace(p.GetName()) && p.GetChildren().Count == 0),
            "Compound labels have readable names without decorative automation children");
        check(labels.OfType<SummaryButton>().Any() && labels.OfType<SummaryButton>().All(b =>
                ControlAutomationPeer.CreatePeerForElement(b).GetProvider<IInvokeProvider>() != null),
            "Labelled buttons still support the automation Invoke action");
        check(!labels.Any(c => c.GetVisualDescendants().OfType<Control>().Any(d => d.Focusable && d.IsEffectivelyVisible)),
            "Grouped label templates contain no other interactive controls");
    }
}
