using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.Controls;
using MC1.Windows.Views;

internal static class SummaryChecks
{
    public static HashSet<Control> Navigation(Window window, Action<bool, string> check)
    {
        var controls = new HashSet<Control>();
        var visited = new HashSet<AutomationPeer>();
        bool Visit(AutomationPeer peer)
        {
            if (!visited.Add(peer)) return false;
            if (peer is ControlAutomationPeer item) controls.Add(item.Owner);
            return peer.GetChildren().All(child => child.GetParent() == peer && Visit(child));
        }
        check(Visit(ControlAutomationPeer.CreatePeerForElement(window)),
            "Automation navigation is unique with consistent parent links");
        return controls;
    }

    public static void Chat(MainWindow window, Action<bool, string> check)
    {
        var reachable = Navigation(window, check);
        ControlAutomationPeer Peer(string name) => ControlAutomationPeer.CreatePeerForElement(
            reachable.Single(c => c.Name == name && c.IsEffectivelyVisible)) as ControlAutomationPeer
            ?? throw new InvalidOperationException(name);
        var filters = Peer("FilterStrip");
        var selected = filters.GetProvider<ISelectionProvider>()?.GetSelection();
        check(selected is [var current] && filters.GetChildren().Contains(current) &&
              filters.GetChildren().Count(c => c.GetProvider<ISelectionItemProvider>() != null &&
                  !string.IsNullOrWhiteSpace(c.GetName())) == 5,
            "All five filter labels and the selected filter are accessible");
        check(Peer("Scroller").GetProvider<IScrollProvider>() != null &&
              Peer("Composer").GetProvider<IValueProvider>() != null,
            "Message scrolling and composer editing remain available");
        var search = Peer("ChatSearch");
        var value = search.GetProvider<IValueProvider>()!;
        var original = value.Value;
        try
        {
            value.SetValue("Public");
            ChatNavigationChecks.Paint(window);
            check(value.Value == "Public" && search.GetChildren().Any(p =>
                p.GetProvider<IInvokeProvider>() != null && p.GetParent() == search),
                "Editing the accessible search box exposes its clear button");
        }
        finally
        {
            value.SetValue(original ?? "");
            ChatNavigationChecks.Paint(window);
        }
        check(search.GetChildren().All(p => p.GetProvider<IInvokeProvider>() == null),
            "Clearing search removes the hidden action");
    }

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
        var reachable = Navigation(window, check);
        var rows = window.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(r => r.IsEffectivelyVisible && r.Content is ISummaryRow);
        check(rows.All(r =>
        {
            var peer = ControlAutomationPeer.CreatePeerForElement(r);
            return reachable.Contains(r) && peer.GetName() == ((ISummaryRow)r.Content!).AccessibleName &&
                   peer.GetProvider<ISelectionItemProvider>() != null && peer.GetChildren().Count == 0 &&
                   !r.GetVisualDescendants().OfType<Control>().Any(c => c.IsEffectivelyVisible && c.Focusable);
        }), "Navigation and chat rows expose their live label and native selection without nested actions");
        check(labels.All(reachable.Contains), "Grouped labels and actions are reachable from the window");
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
