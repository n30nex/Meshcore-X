using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

/// <summary>Single-view host for the shared workspace and in-app onboarding cards.</summary>
public partial class MobileShell : UserControl
{
    private readonly List<ContentControl> _cards = [];
    private bool _foreground = true;

    public MobileShell()
    {
        InitializeComponent();
        Workspace.Child = new ShellView(mobile: true);
    }

    public bool IsForeground
    {
        get => _foreground;
        set
        {
            if (_foreground == value) return;
            _foreground = value;
            if (DataContext is MainWindowViewModel vm) vm.SetMobileForeground(value);
            UpdateAnimation();
        }
    }

    private void UpdateAnimation()
    {
        if (Workspace.Child is ShellView shell)
            shell.InForeground = IsForeground && _cards.Count == 0;
    }

    public bool HandleBack()
    {
        if (_cards.Count != 0)
        {
            switch (_cards[^1].Content)
            {
                case WelcomeGuideViewModel guide:
                    (guide.HasBack ? guide.BackCommand : guide.LaterCommand).Execute(null);
                    break;
                case RadioSetupViewModel radio: radio.SkipCommand.Execute(null); break;
                case RegionPickerViewModel region: region.CancelCommand.Execute(null); break;
            }
            return true;
        }
        if (Workspace.Child is ShellView { CartoOpen: true } shell)
        {
            shell.CartoEscape();
            return true;
        }
        if (DataContext is not MainWindowViewModel vm) return false;
        if (vm.Search.IsOpen) vm.Search.Close();
        else if (vm.ConnectionOpen) vm.CloseConnection();
        else if (vm.CurrentPage == vm.Home && Workspace.GetVisualDescendants()
                 .OfType<HomeView>().FirstOrDefault()?.CloseEditor() == true) return true;
        else if (vm.SelectedNav.Page == Page.Chats && vm.Chats.Active is { } chat)
        {
            if (chat.InspectionOpen) chat.CloseInspectionCommand.Execute(null);
            else if (chat.Finding) chat.CloseFind();
            else vm.Chats.CloseActive();
        }
        else if (vm.SelectedNav.Page == Page.Contacts && vm.Contacts.Detail != null)
            vm.Contacts.CloseInspectorCommand.Execute(null);
        else if (vm.SelectedNav.Page == Page.Tools && vm.Tools.Current == vm.Tools.Network &&
                 vm.Tools.Network.TryBack()) return true;
        else if (vm.SelectedNav.Page == Page.Tools && vm.Tools.Current is RxLogViewModel { Selected: not null } log)
            log.Selected = null;
        else if (vm.SelectedNav.Page == Page.Map && vm.Map.HasSelection)
            vm.Map.CloseSelectionCommand.Execute(null);
        else if (vm.SelectedNav.Page == Page.Map && vm.Map.IsDownloadPanelOpen)
            vm.Map.ToggleDownloadPanelCommand.Execute(null);
        else if (vm.SelectedNav.Page == Page.Map &&
                 this.GetVisualDescendants().OfType<MapView>().FirstOrDefault()?.CloseMobileTools() == true)
            return true;
        else if (vm.SelectedNav.Page == Page.Map && vm.Map.ShowReturnToChat)
            vm.Map.ReturnToChatCommand.Execute(null);
        else
        {
            var start = AppHost.Core.Settings.Current.StartOnHome ? Page.Home : Page.Chats;
            if (vm.SelectedNav.Page == start) return false;
            vm.Navigate(start);
        }
        return true;
    }

    public Task ShowOverlayAsync(object viewModel, double width = 620)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new ContentControl { Content = viewModel };
        var card = new Border
        {
            Classes = { "overlaycard" }, MaxWidth = width, Margin = new Thickness(8),
            VerticalAlignment = viewModel is RegionPickerViewModel ? VerticalAlignment.Stretch : VerticalAlignment.Bottom,
            Child = viewModel is RegionPickerViewModel ? host : new ScrollViewer { Content = host }
        };
        var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(220, 5, 14, 19)), Child = card };
        void Close() => Dispatcher.UIThread.Post(() =>
        {
            Root.Children.Remove(backdrop);
            _cards.Remove(host);
            Workspace.IsEnabled = _cards.Count == 0;
            UpdateAnimation();
            done.TrySetResult();
        });
        switch (viewModel)
        {
            case WelcomeGuideViewModel guide: guide.Close = Close; break;
            case RadioSetupViewModel radio: radio.Close = Close; break;
            case RegionPickerViewModel region: region.Close = Close; break;
            default: throw new ArgumentException("Unknown onboarding page", nameof(viewModel));
        }
        Workspace.IsEnabled = false;
        _cards.Add(host);
        Root.Children.Add(backdrop);
        UpdateAnimation();
        return done.Task;
    }

    public bool SwitchLanguage(string? setting)
    {
        AppHost.Core.Settings.Update(s => s.Language = string.IsNullOrEmpty(setting) ? null : setting);
        var code = L.Resolve(setting);
        if (code == L.Code) return false;
        L.SetLanguage(code);
        var page = AppHost.Main?.SelectedNav?.Page ?? Page.Chats;
        AppHost.Main?.Chats.Active?.Deactivate();
        ViewModelBase.DetachAll();
        var vm = new MainWindowViewModel();
        AppHost.Main = vm;
        vm.Navigate(page);
        RebuildShell(vm);
        AppHost.UnreadChanged?.Invoke(vm.Chats.TotalUnread);
        return true;
    }

    public void RebuildShell(MainWindowViewModel vm)
    {
        Workspace.Child = null;
        DataContext = vm;
        if (!IsForeground) vm.SetMobileForeground(false);
        Workspace.Child = new ShellView(mobile: true);
        foreach (var host in _cards)
        {
            var content = host.Content;
            host.Content = null;
            host.Content = content;
        }
        UpdateAnimation();
    }
}
