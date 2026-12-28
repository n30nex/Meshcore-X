using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class ShellView
{
    // The live Carto host already owns Android Back, Escape, overlays and navigation.
    // Leave the chat inspector mounted so the filter and scroll position survive playback.
    internal static async Task ShowReplayAsync(Control source, PropagationViewModel playback)
    {
        if (source.FindAncestorOfType<ShellView>() is not { DataContext: MainWindowViewModel main } shell ||
            TopLevel.GetTopLevel(shell) is not { } top)
        {
            await AppHost.Dialogs.ShowDialog(playback, "Packet replay", 980, 690);
            return;
        }
        if (shell.CartoOpen || shell._openingCarto || !playback.HasRoutes) return;
        var state = main.Carto;
        var view = new PropagationView { DataContext = playback };
        var focus = top.FocusManager?.GetFocusedElement() as Control;
        void Fullscreen()
        {
            if (top is not Window window) return;
            if (shell._restoreState != null) shell.CartoEscape();
            else
            {
                shell._restoreState = window.WindowState;
                window.WindowState = WindowState.FullScreen;
            }
        }
        void VisibilityChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CartoViewModel.Foreground) && !state.Foreground)
                playback.Playing = false;
        }
        void Dismiss()
        {
            if (shell._dismissCarto == null) return;
            shell._dismissCarto = null;
            state.CloseRequested -= Dismiss;
            state.PropertyChanged -= VisibilityChanged;
            shell.CartoHost.Content = null;
            if (shell._restoreState != null) shell.CartoEscape();
            state.Expanded = false;
            if (shell.IsLoaded && main.SelectedNav.Page == Page.Chats) main.Chats.SetVisible(true);
            if (focus?.IsEffectivelyVisible == true) focus.Focus();
        }
        view.ConfigureHost(Dismiss, top is Window ? Fullscreen : null);
        shell._dismissCarto = Dismiss;
        state.CloseRequested += Dismiss;
        state.PropertyChanged += VisibilityChanged;
        if (main.IsChatsShown) main.Chats.SetVisible(false, forReplay: true);
        state.Expanded = true;
        shell.CartoHost.Content = view;
        shell.CartoHost.ApplyTemplate();
        shell.CartoHost.Presenter?.UpdateChild();
    }
}
