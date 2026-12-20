using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ContactsView : UserControl
{
    public ContactsView()
    {
        InitializeComponent();
        // Keep the existing list and its scroll position when an inspector takes the whole page.
        void LayoutPanes()
        {
            var compact = Split.Bounds.Width < 760;
            var hasProfile = ProfileContent.Content != null;
            DirectoryPane.IsVisible = !compact || !hasProfile;
            ProfilePane.IsVisible = !compact || hasProfile;
            ResizeList.IsVisible = !compact;
            BackToContacts.IsVisible = compact && hasProfile;
            CloseProfile.IsVisible = !compact && hasProfile;

            var list = Split.ColumnDefinitions[0];
            var divider = Split.ColumnDefinitions[1];
            var detail = Split.ColumnDefinitions[2];
            list.MinWidth = compact ? 0 : 286;
            list.MaxWidth = compact ? double.PositiveInfinity : Math.Clamp(Split.Bounds.Width - 430, 286, 580);
            list.Width = compact
                ? (hasProfile ? new GridLength(0) : GridLength.Star)
                : new GridLength(Math.Clamp(AppHost.Core.Settings.Current.ContactPanelWidth, list.MinWidth, list.MaxWidth));
            divider.Width = new GridLength(compact ? 0 : 10);
            detail.Width = ProfilePane.IsVisible ? GridLength.Star : new GridLength(0);
        }
        // The list can be narrow even on a large display after dragging the divider.
        DirectoryPane.SizeChanged += (_, e) => DirectoryPane.Classes.Set("slim", e.NewSize.Width < 370);
        Split.SizeChanged += (_, _) => LayoutPanes();
        ProfileContent.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty) LayoutPanes();
        };
        void SaveWidth()
        {
            var width = Math.Round(Split.ColumnDefinitions[0].ActualWidth);
            if (ResizeList.IsVisible && width >= 286 && AppHost.Core.Settings.Current.ContactPanelWidth != width)
                AppHost.Core.Settings.Update(s => s.ContactPanelWidth = width);
        }
        ResizeList.DragCompleted += (_, _) => SaveWidth();
        ResizeList.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) SaveWidth(); };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && DataContext is ContactsViewModel vm)
        {
            vm.CloseInspectorCommand.Execute(null);
            e.Handled = true;
        }
    }
}
