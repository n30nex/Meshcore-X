using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class NodeManagementView : UserControl
{
    private RemoteAdminWorkspace? _watched;

    public NodeManagementView()
    {
        InitializeComponent();
        CliBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not NodeManagementViewModel vm) return;
            if (e.Key == Key.Enter)
            {
                vm.Admin.SendCliCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down) HistoryKeys.Handle(CliBox, e, vm.Admin.Recall);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnCliLinesChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        Dispatcher.UIThread.Post(() => CliScroll.ScrollToEnd(), DispatcherPriority.Background);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        // The workspace outlives this view (it is kept per node), so unhook from the old one.
        if (_watched is not null) _watched.CliLines.CollectionChanged -= OnCliLinesChanged;
        _watched = (DataContext as NodeManagementViewModel)?.Admin;
        if (_watched is not null) _watched.CliLines.CollectionChanged += OnCliLinesChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_watched is null) return;
        _watched.CliLines.CollectionChanged -= OnCliLinesChanged;
        _watched.CliLines.CollectionChanged += OnCliLinesChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_watched is not null) _watched.CliLines.CollectionChanged -= OnCliLinesChanged;
        (DataContext as NodeManagementViewModel)?.Detached();
    }
}
