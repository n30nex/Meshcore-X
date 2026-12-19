using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ChatsView : UserControl
{
    public ChatsView()
    {
        InitializeComponent();
        void ApplyWidth()
        {
            var column = Split.ColumnDefinitions[0];
            column.MinWidth = 232;
            column.MaxWidth = Math.Clamp(Split.Bounds.Width - 410, 232, 470);
            column.Width = new GridLength(Math.Clamp(AppHost.Core.Settings.Current.ChatSidebarWidth, column.MinWidth, column.MaxWidth));
        }
        void UpdateWidth() => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyWidth);
        AttachedToVisualTree += (_, _) => { AppHost.Core.Settings.Changed += UpdateWidth; ApplyWidth(); };
        DetachedFromVisualTree += (_, _) => AppHost.Core.Settings.Changed -= UpdateWidth;
        Split.SizeChanged += (_, _) => ApplyWidth();
        void SaveWidth()
        {
            var width = Math.Round(Split.ColumnDefinitions[0].Width.Value);
            if (width >= 232 && width != AppHost.Core.Settings.Current.ChatSidebarWidth)
                AppHost.Core.Settings.Update(s => s.ChatSidebarWidth = width);
        }
        SidebarSplitter.DragCompleted += (_, _) => SaveWidth();
        SidebarSplitter.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) SaveWidth(); };
        // Section headings sit in the list like rows but can't be selected (containers are reused, so set both ways).
        ConversationList.ContainerPrepared += (_, e) =>
        {
            if (e.Container is not ListBoxItem item) return;
            var header = ConversationList.ItemFromContainer(item) is ChatSectionHeader;
            item.Classes.Set("sectionheader", header);
        };
        // Clicking the chat that is already open: a chat marked unread while open counts as opened again.
        ConversationList.AddHandler(TappedEvent, (_, e) =>
        {
            if (DataContext is ChatsViewModel vm && (e.Source as Control)?.DataContext is ConversationListItem row) vm.ReopenActive(row.Key);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape && DataContext is ChatsViewModel { Active: { InspectionOpen: true } chat })
        {
            chat.CloseInspectionCommand.Execute(null);
            e.Handled = true;
        }
    }
}
