using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class SettingsView : UserControl
{
    /// <summary>Below this width use a category picker next to search to leave the page room to scroll.</summary>
    private const double NarrowWidth = 720;
    private bool? _narrow;
    private bool _stacked;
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

    // UniformGrid keeps the targets equal but does not provide directional navigation.
    private void InlineChoiceKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not ListBox choices || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right)) return;
        choices.SelectedIndex = e.Key == Key.Left ? 0 : 1;
        choices.ContainerFromIndex(choices.SelectedIndex)?.Focus(NavigationMethod.Directional);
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
        foreach (var parent in row.GetVisualAncestors().OfType<Expander>()) parent.IsExpanded = true;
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

    private void PalettesSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (sender is not ItemsControl themes ||
            themes.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.UniformGrid>().FirstOrDefault() is not { } grid) return;
        // On wide screens balance the six quick picks in two rows and the full set in five.
        grid.Columns = e.NewSize.Width switch
        {
            < 250 => 1, < 480 => 2, < 680 => 3,
            _ => themes.ItemCount > 6 ? 4 : 3
        };
    }

    private void ApplyLayout(double width)
    {
        var phone = this.FindAncestorOfType<MobileShell>() is not null;
        var narrow = phone || width < NarrowWidth;
        if (!narrow) NavHost.Width = width < 900 ? 212 : 238;
        bool stacked = phone || width < 480;
        if (_narrow == narrow && _stacked == stacked) return;
        _stacked = stacked;
        DockPanel.SetDock(CompactCategory, stacked ? Dock.Top : Dock.Left);
        CompactCategory.Width = stacked ? double.NaN : 202;
        CompactCategory.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        CompactCategory.Margin = stacked ? new Thickness(0, 0, 0, 4) : new Thickness(0, 0, 8, 0);
        CompactCategory.MinHeight = SettingSearch.MinHeight = stacked ? 48 : 42;
        SettingSearch.VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center;
        RepeaterCommandMode.MinHeight = stacked ? 48 : 36;
        _narrow = narrow;
        NavTitle.IsVisible = CategoryList.IsVisible = !narrow;
        CompactCategory.IsVisible = narrow;
        SettingSearch.Margin = narrow ? default : new Thickness(0, 0, 0, 10);
        if (narrow)
        {
            Grid.SetColumn(NavHost, 0);
            Grid.SetColumnSpan(NavHost, 2);
            Grid.SetRow(NavHost, 0);
            Grid.SetRowSpan(NavHost, 1);
            NavHost.Width = double.NaN;
            NavHost.Padding = new Thickness(8);
            NavHost.Margin = new Thickness(12, 4, 12, 0);
            Grid.SetColumn(PageScroller, 0);
            Grid.SetColumnSpan(PageScroller, 2);
            PageHost.Margin = new Thickness(16, 16, 16, 24);
            if (phone)
            {
                Root.Classes.Set("phone", true);
                Setting_ChatFontSize.Hint = $"Default {AppSettings.PhoneChatSize}";
                Setting_BubbleSpacing.Hint = $"Default {AppSettings.PhoneBubbleSpacing}";
                NavHost.Padding = new Thickness(4);
                PageHost.Margin = new Thickness(12, 6, 12, 16);
            }
        }
        else
        {
            Grid.SetColumn(NavHost, 0);
            Grid.SetColumnSpan(NavHost, 1);
            Grid.SetRow(NavHost, 0);
            Grid.SetRowSpan(NavHost, 2);
            NavHost.Padding = new Thickness(12, 16, 12, 12);
            NavHost.Margin = new Thickness(12, 4, 0, 10);
            Grid.SetColumn(PageScroller, 1);
            Grid.SetColumnSpan(PageScroller, 1);
            PageHost.Margin = new Thickness(20, 14, 20, 20);
        }
    }
}
