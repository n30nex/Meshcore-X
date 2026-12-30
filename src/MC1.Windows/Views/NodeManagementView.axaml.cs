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
        SizeChanged += (_, e) =>
        {
            // Match the desktop workspace zoom while keeping small windows usable.
            if (OperatingSystem.IsAndroid()) return;
            var preferred = AppHost.Core.Settings.Current.FontScale;
            var limit = Math.Max(1, Math.Min(e.NewSize.Width / 360, e.NewSize.Height / 320));
            var scale = Math.Min(preferred, limit);
            if ((WorkspaceScale.LayoutTransform as Avalonia.Media.ScaleTransform)?.ScaleX != scale)
                WorkspaceScale.LayoutTransform = new Avalonia.Media.ScaleTransform(scale, scale);
        };
        Layout.SizeChanged += (_, e) => ArrangeSections(e.NewSize.Width);
        Sections.SelectionChanged += (_, e) =>
        {
            if (e.Source == Sections) _watched?.ShowHistory(Sections.SelectedItem == HistorySection);
        };
        // Navigation alone is local. Only an explicit quick action asks the radio for fresh data.
        QuickTelemetry.Click += (_, _) =>
        {
            if (DataContext is not NodeManagementViewModel vm || vm.Admin.Busy) return;
            Sections.SelectedItem = TelemetrySection;
            vm.Admin.RequestTelemetryCommand.Execute(null);
        };
        QuickNeighbours.Click += (_, _) =>
        {
            if (DataContext is not NodeManagementViewModel vm || vm.Admin.Busy) return;
            Sections.SelectedItem = NeighboursSection;
            vm.Admin.RequestNeighboursCommand.Execute(null);
        };
        CliPicker.SelectionChanged += (_, _) =>
        {
            if (DataContext is not NodeManagementViewModel vm || CliPicker.SelectedItem is not string command) return;
            CliPicker.SelectedIndex = -1;
            vm.Admin.CliInput = command;
            CliBox.Focus();
            CliBox.CaretIndex = command.Length;
        };
        CliBox.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not NodeManagementViewModel vm) return;
            if (e.Key == Key.Enter)
            {
                if (!vm.Admin.Busy && vm.Admin.SendCliCommand.CanExecute(null))
                    vm.Admin.SendCliCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && vm.Admin.CliInput.Length > 0)
            {
                vm.Admin.CliInput = "";
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && e.KeyModifiers == KeyModifiers.None &&
                     vm.Admin.CliInput.Length > 0 && vm.Admin.CliChoices.FirstOrDefault() is { } match &&
                     match.Length > vm.Admin.CliInput.Length)
            {
                vm.Admin.CliInput = match;
                CliBox.CaretIndex = match.Length;
                e.Handled = true;
            }
            else if (e.Key is Key.Up or Key.Down) HistoryKeys.Handle(CliBox, e, vm.Admin.Recall);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void ArrangeSections(double width)
    {
        ReadActions.Columns = AdminActions.Columns = width < 600 ? 2 : 4;
        var compact = width < 800;
        Layout.Classes.Set("compact", compact);
        SectionPicker.IsVisible = compact;
        Grid.SetRow(Session, compact ? 1 : 0);
        Grid.SetColumn(Session, compact ? 0 : 2);
        Grid.SetColumnSpan(Session, compact ? 3 : 1);
        Session.Margin = compact ? new Thickness(0, 6, 0, 0) : default;
        Grid.SetRow(Terminal, compact ? 1 : 0);
        Grid.SetColumn(Terminal, compact ? 0 : 2);
        Grid.SetColumnSpan(Terminal, compact ? 2 : 1);
        Terminal.Margin = compact ? new Thickness(0, 6, 0, 0) : new Thickness(8, 0, 0, 0);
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
        _watched.ShowHistory(Sections.SelectedItem == HistorySection);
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
