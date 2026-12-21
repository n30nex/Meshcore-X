using System.ComponentModel;
using Avalonia.Controls;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

/// <summary>Native full-window Carto for hosts without a Windows WebView2 controller.</summary>
public partial class CartoExpandedView : UserControl
{
    public event Action? BackRequested;
    public event Action? FullscreenRequested;

    public CartoExpandedView()
    {
        InitializeComponent();
        BackButton.Click += (_, _) => BackRequested?.Invoke();
        FullscreenButton.Click += (_, _) => FullscreenRequested?.Invoke();
        WebButton.Click += (_, _) => AppHost.Dialogs.OpenUrl("https://carto.canadaverse.org/");
        for (int i = 0; i < Ranges.Children.Count; i++)
        {
            int index = i;
            ((Button)Ranges.Children[i]).Click += (_, _) =>
            {
                if (DataContext is CartoViewModel state) state.RouteIndex = index;
            };
        }
        SizeChanged += (_, e) =>
        {
            RoutesLabel.IsVisible = e.NewSize.Width >= 420;
            WebLabel.IsVisible = e.NewSize.Width >= 530;
        };
    }

    internal void Open(CartoViewModel state, bool canFullscreen)
    {
        DataContext = state;
        FullscreenButton.IsVisible = canFullscreen;
        Map.ConfigureExpanded();
        void Update()
        {
            Map.SetExpandedActive(state.Foreground);
            for (int i = 0; i < Ranges.Children.Count; i++)
                Ranges.Children[i].Classes.Set("selected", i == state.RouteIndex);
        }
        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CartoViewModel.Foreground) or nameof(CartoViewModel.RouteIndex))
                Update();
        }

        state.PropertyChanged += Changed;
        DetachedFromVisualTree += (_, _) => state.PropertyChanged -= Changed;
        Update();
    }
}

public partial class CartoMiniView
{
    // Preserve the same gestures, local camera and route history in the enlarged map.
    // On the shell, Active is false while expanded so only this map follows Foreground.
    internal void ConfigureExpanded()
    {
        MiniTitle.Text = "Live Carto";
        HistoryButton.IsVisible = ExpandButton.IsVisible = false;
        Grid.SetColumn(MotionButton, 3);
        MiniTools.ColumnDefinitions = new ColumnDefinitions("*,*,*,*");
        Surface.ClearValue(CartoSurface.ActiveProperty);
    }

    internal void SetExpandedActive(bool foreground) => Surface.Active = foreground;
}
