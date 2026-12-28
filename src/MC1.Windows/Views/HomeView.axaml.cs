using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public sealed record HomeEditorRow(string Id, string Label, bool Collapsed, int Index, int Count)
{
    public string Icon => Collapsed ? "Icon.EyeOff" : "Icon.Eye";
    public string ToggleLabel => (Collapsed ? "Expand " : "Collapse ") + Label;
    public string UpLabel => "Move " + Label + " up";
    public string DownLabel => "Move " + Label + " down";
    public bool CanMoveUp => Index > 0;
    public bool CanMoveDown => Index + 1 < Count;
}

public partial class HomeView : UserControl
{
    private readonly Dictionary<string, (Control Card, string Title)> _widgets;
    private readonly Dictionary<string, Button> _collapsedButtons = [];
    private string[] _order;
    private HashSet<string> _collapsed;
    private bool? _narrow;
    private IPointer? _drag;
    private Grid? _target;
    private string? _dragged;

    public HomeView()
    {
        InitializeComponent();
        _widgets = new()
        {
            ["overview"] = (OverviewCard, "Network pulse"),
            ["chats"] = (ChatsCard, "Recent chats"),
            ["map"] = (MapCard, "Activity map"),
            ["watch"] = (WatchCard, "Repeater watch"),
            ["health"] = (HealthCard, "Mesh health"),
            ["routes"] = (RoutesCard, "Recent routes"),
            ["stations"] = (StationsCard, "Active repeaters"),
            ["beacon"] = (BeaconCard, "Beacon"),
        };
        var settings = AppHost.Core.Settings.Current;
        _order = HomeDashboard.Order(settings.HomeOrder);
        _collapsed = new HashSet<string>(settings.CollapsedWidgets ?? []);
        Cards.Children.Remove(OverviewCard);
        LayoutCards(false);
        SizeChanged += (_, e) => LayoutCards(e.NewSize.Width < 720);
    }

    private void LayoutCards(bool narrow)
    {
        if (narrow == _narrow) return;
        _narrow = narrow;
        Cards.Classes.Set("phone", narrow);
        Cards.Margin = narrow ? new Thickness(8, 3, 8, 8) : new Thickness(18, 8, 18, 16);
        Cards.Spacing = narrow ? 8 : 12;
        Heading.IsVisible = !narrow;
        RadioCard.Padding = narrow ? new Thickness(9, 6) : new Thickness(14, 10);
        RadioIcon.Width = RadioIcon.Height = narrow ? 32 : 38;
        RadioLayout.ColumnSpacing = narrow ? 8 : 12;
        RadioLayout.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(Battery, narrow ? 1 : 2);
        Grid.SetRow(Battery, narrow ? 1 : 0);
        foreach (var child in RadioLayout.Children)
            if (child == RadioIcon || child is Button) Grid.SetRowSpan(child, narrow ? 2 : 1);

        Nearby.Spacing = Conversations.Spacing = Activity.RowSpacing = Cards.Spacing;
        HomeMini.Height = narrow ? 282 : 358;
        Activity.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,*");
        Activity.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(Nearby, narrow ? 0 : 1);
        Nearby.IsVisible = !narrow;
        PlaceCards();
    }

    private void PlaceCards()
    {
        var overviewFirst = _order[0] == "overview";
        bool stack = _narrow == true || !overviewFirst;
        Overview.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "1.15*,*");
        Overview.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
        Grid.SetColumn(ActivityLog, stack ? 0 : 1);
        Grid.SetRow(ActivityLog, stack ? 1 : 0);

        var left = new List<Control>();
        var right = new List<Control>();
        var top = new List<Control>();
        foreach (var id in _order)
        {
            var (card, title) = _widgets[id];
            Control widget = card;
            if (_collapsed.Contains(id))
            {
                if (!_collapsedButtons.TryGetValue(id, out var button))
                {
                    button = new Button { Content = "›   " + title, Classes = { "homeRow" }, MinHeight = 44 };
                    button.Click += (_, _) => Toggle(id);
                    _collapsedButtons[id] = button;
                }
                widget = button;
            }

            if (id == "overview" && overviewFirst) top.Add(widget);
            else if (_narrow == true || left.Count == right.Count) left.Add(widget);
            else right.Add(widget);
        }

        // Avoid remounting the map if a different card is folded or changes columns.
        Prune(Summary, top);
        Prune(Conversations, left);
        Prune(Nearby, right);
        Align(Summary, top);
        Align(Conversations, left);
        Align(Nearby, right);
        Summary.IsVisible = top.Count != 0;
    }

    private static void Prune(StackPanel panel, List<Control> wanted)
    {
        for (var i = panel.Children.Count - 1; i >= 0; i--)
            if (!wanted.Contains(panel.Children[i])) panel.Children.RemoveAt(i);
    }

    private static void Align(StackPanel panel, List<Control> wanted)
    {
        for (var i = 0; i < wanted.Count; i++)
        {
            var index = panel.Children.IndexOf(wanted[i]);
            if (index < 0) panel.Children.Insert(i, wanted[i]);
            else if (index != i) panel.Children.Move(index, i);
        }
    }

    private void ShowRows() => WidgetEditor.ItemsSource = _order.Select((id, index) =>
        new HomeEditorRow(id, _widgets[id].Title, _collapsed.Contains(id), index, _order.Length)).ToArray();

    internal bool CloseEditor()
    {
        if (!Editor.IsVisible) return false;
        Editor.IsVisible = false;
        return true;
    }

    private void ToggleEditor(object? sender, RoutedEventArgs e)
    {
        Editor.IsVisible = !Editor.IsVisible;
        if (Editor.IsVisible) ShowRows();
    }

    private void SaveLayout()
    {
        var settings = AppHost.Core.Settings;
        var previousOrder = settings.Current.HomeOrder;
        var previousCollapsed = settings.Current.CollapsedWidgets;
        try
        {
            settings.Update(s =>
            {
                s.HomeOrder = _order;
                s.CollapsedWidgets = _order.Where(_collapsed.Contains).ToArray();
            });
        }
        catch (Exception ex)
        {
            settings.Current.HomeOrder = previousOrder;
            settings.Current.CollapsedWidgets = previousCollapsed;
            _order = HomeDashboard.Order(previousOrder);
            _collapsed = new HashSet<string>(previousCollapsed ?? []);
            AppHost.Core.Log.Warn("Home", ex.Message);
            AppHost.Main?.ShowToast("Home", "Could not save your layout.");
        }
        PlaceCards();
        if (Editor.IsVisible) ShowRows();
    }

    private void ResetLayout(object? sender, RoutedEventArgs e)
    {
        _order = HomeDashboard.Order(null);
        _collapsed.Clear();
        SaveLayout();
    }

    private void Move(string id, int destination)
    {
        _order = HomeDashboard.Move(_order, id, destination);
        SaveLayout();
    }

    private void Toggle(string id)
    {
        if (!_collapsed.Remove(id)) _collapsed.Add(id);
        SaveLayout();
    }

    private void ToggleCollapsed(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HomeEditorRow row }) Toggle(row.Id);
    }

    private void MoveUp(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HomeEditorRow row }) Move(row.Id, row.Index - 1);
    }

    private void MoveDown(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HomeEditorRow row }) Move(row.Id, row.Index + 1);
    }

    private void StartDrag(object? sender, PointerPressedEventArgs e)
    {
        if (_drag != null || sender is not Border { DataContext: HomeEditorRow row } handle ||
            !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        _drag = e.Pointer;
        _dragged = row.Id;
        _drag.Capture(handle);
        e.Handled = true;
    }

    private void MoveDrag(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _drag) return;
        var row = WidgetEditor.GetVisualDescendants().OfType<Grid>()
            .FirstOrDefault(item => item.Classes.Contains("widgetRow") &&
                new Rect(item.Bounds.Size).Contains(e.GetPosition(item)));
        if (row == _target) return;
        _target?.Classes.Remove("target");
        _target = row;
        _target?.Classes.Add("target");
    }

    private void DropWidget(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _drag) return;
        MoveDrag(sender, e);
        var source = _dragged;
        var target = _target?.DataContext as HomeEditorRow;
        e.Pointer.Capture(null);
        e.Handled = true;
        if (source != null && target != null && source != target.Id) Move(source, target.Index);
    }

    private void CancelDrag(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_drag != e.Pointer) return;
        _target?.Classes.Remove("target");
        _target = null;
        _dragged = null;
        _drag = null;
    }
}
