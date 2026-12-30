using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Threading;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Views;

public partial class CliView : UserControl
{
    private CliViewModel? _vm;
    private bool? _compact;

    public CliView()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            var mobile = this.FindAncestorOfType<MobileShell>() != null;
            var compact = mobile || e.NewSize.Width < 620;
            DevicePrompt.IsVisible = e.NewSize.Width >= (mobile ? 440 : 520);
            TargetPicker.MaxWidth = compact ? double.PositiveInfinity : Math.Max(240, e.NewSize.Width * .45);
            if (_compact != compact)
            {
                _compact = compact;
                TargetPicker.MinWidth = compact ? 0 : 240;
                TargetPicker.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                Destination.ColumnDefinitions = new ColumnDefinitions(compact ? "*,Auto" : "Auto,*,Auto");
                Destination.RowDefinitions = new RowDefinitions("Auto,Auto");
                Grid.SetColumn(SignIn, compact ? 1 : 2);
                Grid.SetColumn(SessionHint, compact ? 0 : 1);
                Grid.SetColumnSpan(SessionHint, compact ? 2 : 1);
                Grid.SetRow(SessionHint, compact ? 1 : 0);
                SessionHint.Margin = compact ? new Avalonia.Thickness(0,4,0,0) : new Avalonia.Thickness(10,0);
                var height = mobile ? 48 : compact ? 44 : 34;
                TargetPicker.MinHeight = SignIn.MinHeight = StarCommand.MinHeight = FavouritePicker.MinHeight =
                    InputBox.MinHeight = RunCommand.MinHeight = height;
                StarCommand.MinWidth = RunCommand.MinWidth = Math.Max(44, height);
            }
            if (!mobile) return;
            TerminalPage.Margin = new Avalonia.Thickness(12, 6, 12, 8);
            CommandHint.Text = L.T("Choose a radio or a remote node.");
            Heading.IsVisible = e.NewSize.Height > 360;
            Destination.IsVisible = e.NewSize.Height > 170;
        };
        Loaded += (_, _) => Observe(DataContext as CliViewModel);
        Unloaded += (_, _) => Observe(null);
        FavouritePicker.SelectionChanged += (_, _) =>
        {
            if (_vm == null || FavouritePicker.SelectedItem is not string value) return;
            FavouritePicker.SelectedIndex = -1;
            _vm.Input = value;
            InputBox.Focus();
            InputBox.CaretIndex = value.Length;
        };
        InputBox.AddHandler(KeyDownEvent, OnInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (IsLoaded) Observe(DataContext as CliViewModel);
    }

    private void Observe(CliViewModel? value)
    {
        if (ReferenceEquals(value, _vm)) return;
        if (_vm is not null) _vm.LinesAppended -= ScrollToEnd;
        _vm = value;
        if (value == null) return;
        value.LinesAppended += ScrollToEnd;
        ScrollToEnd();
        if (!OperatingSystem.IsAndroid())
            Dispatcher.UIThread.Post(() => { if (_vm == value && IsLoaded) InputBox.Focus(); }, DispatcherPriority.Background);
    }

    private void ScrollToEnd() => Dispatcher.UIThread.Post(() => OutputScroll.ScrollToEnd(), DispatcherPriority.Background);

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (_vm is null) return;
        switch (e.Key)
        {
            case Key.Enter:
                if (!_vm.IsBusy && _vm.SubmitCommand.CanExecute(null)) _vm.SubmitCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
            case Key.Down:
                HistoryKeys.Handle(InputBox, e, _vm.Recall);
                break;
            case Key.Escape when _vm.Input.Length > 0:
                _vm.Input = "";
                e.Handled = true;
                break;
            case Key.Tab when e.KeyModifiers == KeyModifiers.None && _vm.Complete():
                InputBox.CaretIndex = InputBox.Text?.Length ?? 0;
                e.Handled = true;
                break;
        }
    }
}
