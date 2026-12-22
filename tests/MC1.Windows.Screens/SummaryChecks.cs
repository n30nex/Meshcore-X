using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.Controls;

internal static class SummaryChecks
{
    public static void Run(Window window, Action<bool, string> check)
    {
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
