using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class SettingsView : UserControl
{
    /// <summary>Below this width the category list moves from the left column to a strip across the top.</summary>
    private const double NarrowWidth = 720;
    private bool? _narrow;
    private SettingsViewModel? _model;
    private Control? _highlight;

    public SettingsView()
    {
        InitializeComponent();
        Root.SizeChanged += (_, e) => ApplyLayout(e.NewSize.Width);
        CategoryList.SelectionChanged += (_, _) => PageScroller.Offset = default;
        DataContextChanged += (_, _) => { if (IsLoaded) Observe(DataContext as SettingsViewModel); };
        Loaded += (_, _) => Observe(DataContext as SettingsViewModel);
        Unloaded += (_, _) => Observe(null);
    }

    private void Observe(SettingsViewModel? model)
    {
        if (_model is not null) _model.PropertyChanged -= SettingsChanged;
        _model = model;
        if (model is null) return;
        model.PropertyChanged += SettingsChanged;
        RevealRequestedSetting();
    }

    private void SearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SettingsViewModel model) return;
        if (e.Key == Key.Escape) model.SearchQuery = "";
        else if (e.Key == Key.Enter && model.SearchResults.FirstOrDefault() is { } result) model.ShowSetting(result.Id);
        else return;
        e.Handled = true;
    }

    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.SearchQuery)) PageScroller.Offset = default;
        if (e.PropertyName == nameof(SettingsViewModel.RequestedSettingId)) RevealRequestedSetting();
    }

    private void RevealRequestedSetting()
    {
        _highlight?.Classes.Remove("match");
        _highlight = null;
        if (_model?.RequestedSettingId is not { } id || this.FindControl<Control>("Setting_" + id) is not { } row) return;
        _highlight = row;
        row.Classes.Add("match");
        if (row is Expander details) details.IsExpanded = true;
        // Wait until the selected category has been measured, including navigation via Ctrl+K.
        Dispatcher.UIThread.Post(() =>
        {
            if (_model?.RequestedSettingId != id || !row.IsEffectivelyVisible) return;
            var control = row.Focusable ? row : row.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(c => c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled);
            control?.Focus(NavigationMethod.Tab);
            // Place headings high enough that the controls below them are also visible.
            if (row.TranslatePoint(default, PageHost) is { } point)
                PageScroller.Offset = new Vector(0, Math.Max(0, point.Y + PageHost.Margin.Top - PageScroller.Viewport.Height * 0.16));
            else row.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void ApplyLayout(double width)
    {
        var narrow = width < NarrowWidth;
        if (!narrow) NavHost.Width = width < 900 ? 200 : 230;
        if (_narrow == narrow) return;
        _narrow = narrow;
        if (narrow)
        {
            Grid.SetColumn(NavHost, 0);
            Grid.SetColumnSpan(NavHost, 2);
            Grid.SetRow(NavHost, 0);
            Grid.SetRowSpan(NavHost, 1);
            NavHost.Width = double.NaN;
            NavHost.Padding = new Thickness(16, 14, 16, 4);
            NavHost.BorderThickness = new Thickness(0, 0, 0, 1);
            NavTitle.Margin = new Thickness(2, 0, 0, 10);
            CategoryList.Classes.Add("strip");
            Grid.SetColumn(PageScroller, 0);
            Grid.SetColumnSpan(PageScroller, 2);
            PageHost.Margin = new Thickness(16, 16, 16, 24);
        }
        else
        {
            Grid.SetColumn(NavHost, 0);
            Grid.SetColumnSpan(NavHost, 1);
            Grid.SetRow(NavHost, 0);
            Grid.SetRowSpan(NavHost, 2);
            NavHost.Padding = new Thickness(14, 20, 10, 12);
            NavHost.BorderThickness = new Thickness(0, 0, 1, 0);
            NavTitle.Margin = new Thickness(10, 0, 0, 14);
            CategoryList.Classes.Remove("strip");
            Grid.SetColumn(PageScroller, 1);
            Grid.SetColumnSpan(PageScroller, 1);
            PageHost.Margin = new Thickness(28, 22, 28, 28);
        }
    }
}
