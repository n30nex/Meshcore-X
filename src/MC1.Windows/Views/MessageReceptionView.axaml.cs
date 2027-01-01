using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class MessageReceptionView : UserControl
{
    private MessageReceptionViewModel? _packet;

    public MessageReceptionView()
    {
        InitializeComponent();
        DetailsScroll.ScrollChanged += (_, _) =>
        {
            if (DataContext is MessageReceptionViewModel vm) vm.ScrollOffset = DetailsScroll.Offset.Y;
        };
        DataContextChanged += (_, _) =>
        {
            if (_packet != null) _packet.PropertyChanged -= PacketChanged;
            _packet = DataContext as MessageReceptionViewModel;
            if (_packet != null) _packet.PropertyChanged += PacketChanged;
            UpdatePaths();
            UpdateTimeline();
            if (_packet is not { ScrollOffset: > 0 } vm)
            {
                DetailsScroll.ScrollToHome();
                return;
            }
            // The view locator may create a new inspector. Wait for its content
            // extent before restoring, so the scroll viewer doesn't clamp to zero.
            var offset = vm.ScrollOffset;
            Dispatcher.UIThread.Post(() =>
            {
                if (DataContext == vm) DetailsScroll.Offset = new Vector(0, offset);
            }, DispatcherPriority.Loaded);
        };
        SizeChanged += (_, e) =>
        {
            Excerpt.IsVisible = e.NewSize.Height >= 340;
            PathMap.Classes.Set("compact", e.NewSize.Height < 400);
        };
    }

    private void PacketChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageReceptionViewModel.RouteChoices)) UpdatePaths();
        if (e.PropertyName is nameof(MessageReceptionViewModel.DisplayRows)
            or nameof(MessageReceptionViewModel.TimelineExpanded)) UpdateTimeline();
        if (e.PropertyName == nameof(MessageReceptionViewModel.TimelineExpanded))
            DetailsScroll.ScrollToHome();
    }

    // A report progresses from local copies to resolved routes to Beacon arrivals.
    // Rebind the same row controls instead of tearing down each button, style and
    // binding at every step. Never retain a hidden arrival or truncate a long report.
    private void UpdatePaths() => BindRows<ReceptionPath>(PathRows, "PathTemplate",
        _packet?.RouteChoices ?? [], MessageReceptionViewModel.PathPreviewCount);

    private void UpdateTimeline() => BindRows<ReceptionRow>(TimelineRows, "ArrivalTemplate",
        _packet is { TimelineExpanded: true } vm ? vm.DisplayRows : [], 24);

    private static void BindRows<T>(StackPanel host, string key, IReadOnlyList<T> rows, int idleCapacity)
    {
        var controls = host.Children;
        var template = (IDataTemplate)host.Resources[key]!;
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == controls.Count)
            {
                var row = template.Build(rows[i])!;
                row.DataContext = rows[i];
                controls.Add(row);
            }
            else
            {
                controls[i].DataContext = rows[i];
                controls[i].IsVisible = true;
            }
        }
        while (controls.Count > Math.Max(rows.Count, idleCapacity)) controls.RemoveAt(controls.Count - 1);
        for (var i = rows.Count; i < controls.Count; i++)
        {
            controls[i].IsVisible = false;
            controls[i].DataContext = null;
        }
    }

    private async void OpenReplay(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MessageReceptionViewModel vm)
            await ShellView.ShowReplayAsync(this, vm.CreateReplay());
    }

    private void OnArrivalClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ReceptionRow row, Parent: StackPanel entry } || _packet == null) return;
        // Keyboard, pointer and accessibility activation all raise Click. Resolve
        // the current command here instead of rebinding every pooled row.
        _packet.FocusArrivalCommand.Execute(row);
        // Reveal the opened route, keeping the selected row visible for a long path.
        Dispatcher.UIThread.Post(() =>
        {
            if (entry.DataContext != row || DataContext is not MessageReceptionViewModel vm || vm.Selected != row) return;
            var height = Math.Min(entry.Bounds.Height, DetailsScroll.Viewport.Height);
            entry.BringIntoView(new Rect(0, 0, entry.Bounds.Width, height));
        }, DispatcherPriority.Loaded);
    }
}
