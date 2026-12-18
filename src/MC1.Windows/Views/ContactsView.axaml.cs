using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ContactsView : UserControl
{
    public ContactsView()
    {
        InitializeComponent();
        Split.SizeChanged += (_, e) =>
        {
            var list = Split.ColumnDefinitions[0];
            list.MinWidth = 266;
            list.MaxWidth = Math.Clamp(e.NewSize.Width - 420, 266, 580);
            list.Width = new GridLength(Math.Clamp(AppHost.Core.Settings.Current.ContactPanelWidth, list.MinWidth, list.MaxWidth));
        };
        void SaveWidth()
        {
            var width = Math.Round(Split.ColumnDefinitions[0].ActualWidth);
            if (width >= 266 && AppHost.Core.Settings.Current.ContactPanelWidth != width)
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
