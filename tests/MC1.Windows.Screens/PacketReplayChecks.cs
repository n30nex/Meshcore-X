using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation.Peers;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class PacketReplayChecks
{
    internal static void CheckSurveyLayout(Visual root, Action<bool, string> check)
    {
        var card = root.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "ToolCard");
        var scroll = (ScrollViewer)card.Child!;
        var bar = scroll.GetVisualDescendants().OfType<ScrollBar>().Single(b =>
            b.IsEffectivelyVisible && b.Orientation == Avalonia.Layout.Orientation.Vertical);
        double left = bar.TranslatePoint(default, scroll)!.Value.X;
        void CheckEdge(Control control)
        {
            var right = control.TranslatePoint(new Point(control.Bounds.Width, 0), scroll)!.Value.X;
            check(control.IsEffectivelyVisible && control.Bounds.Width > 0 && right <= left + .5,
                $"{(control as Button)?.Content ?? "Survey coordinates"} clears the scroll bar at {root.Bounds.Width}");
        }
        var controls = scroll.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).ToArray();
        CheckEdge(controls.OfType<TextBox>().Single());
        CheckEdge(controls.OfType<Button>().Single(b => Equals(b.Content, L.T("Clear"))));
        CheckEdge(controls.OfType<Button>().Single(b => Equals(b.Content, L.T("Match GPX"))));
        if (AppHost.GetPcLocation != null) CheckEdge(controls.OfType<Button>().Single(b => Equals(b.Content, L.T("Use PC"))));
    }

    public static void Run(ShellView shell, MainWindowViewModel main, Action<int> pump,
        Action<string> shot, Action<bool, string> check)
    {
        var time = DateTimeOffset.Now;
        var a = new PropagationPoint("Cedar", 43.5, -80.5);
        var b = new PropagationPoint("Pine", 43.42, -80.39);
        var gap = new PropagationPoint("Unknown", null, null);
        var replay = new PropagationViewModel("Channel · Test", [
            new("My radio", time, [gap, a, b]),
            new("Beacon", time.AddMilliseconds(260), [a, gap, b]),
            new("Unplaced", time.AddMilliseconds(500), [gap, gap])
        ]);
        replay.CycleSpeedCommand.Execute(null);
        replay.Playing = true;
        replay.Advance(.125);
        check(replay.Position == .25 && replay.Speed == 2, "Speed scales the virtual clock");
        replay.Position = 0;
        check(!replay.Playing, "Scrubbing pauses replay");
        replay.SelectedIndex = 1;
        check(replay.Lines.All(l => l.Dashed), "No solid link across a missing repeater");
        replay.SelectedIndex = 2;
        check(!replay.ShowMap && replay.Steps.Count == 2, "No invented locations in the unplaced route");
        replay.Position = 0;
        var source = shell.GetVisualDescendants().OfType<Control>().First();
        ShellView.ShowReplayAsync(source, replay).GetAwaiter().GetResult();
        pump(120);
        var view = shell.GetVisualDescendants().OfType<PropagationView>().Single();
        var trail = view.GetVisualDescendants().OfType<CartoReplayTrail>().Single();
        var host = shell.FindControl<ContentControl>("CartoHost")!;
        var presenter = ControlAutomationPeer.CreatePeerForElement(host.Presenter!);
        var replayPeer = ControlAutomationPeer.CreatePeerForElement(view);
        check(SummaryChecks.Navigation((Window)TopLevel.GetTopLevel(shell)!, check).Contains(view) &&
              presenter.GetChildren() is [var child] && child == replayPeer && replayPeer.GetParent() != null,
            "Replay is available to Windows accessibility clients");
        replay.Position = 1.3;
        check(shell.CartoOpen && !main.Carto.Active && trail.IsEffectivelyVisible && trail.Bounds.Width > 0,
            "Native Carto trail replay opens without a Beacon region");
        shot("packet-replay");
        replay.Playing = true;
        main.Carto.Foreground = false;
        check(!replay.Playing, "Replay timer pauses when backgrounded");
        main.Carto.Foreground = true;
        view.FindControl<Button>("Return")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(replayPeer.GetParent() == null && host.Presenter!.Child == null && view.DataContext == null && trail.Map == null &&
              !view.IsAttachedToVisualTree() && !replay.Playing, "Closing replay releases its map, data and presenter immediately");
        pump(60);
        check(!shell.CartoOpen && main.Carto.Active && main.SelectedNav.Page == Page.Home, "Back returns to the opening page");
        var compact = new PropagationView { DataContext = replay };
        compact.ConfigureHost(() => { }, null);
        var phone = new Window { Width = 320, Height = 540, Content = compact };
        phone.Show();
        pump(80);
        try
        {
            check(compact.FindControl<Slider>("Scrubber")!.Bounds.Width > 64 &&
                !compact.FindControl<Border>("Sidebar")!.IsVisible, "Narrow replay keeps a usable scrubber");
        }
        finally { phone.Close(); }

        // The fixture owns a private database. A loaded survey must render without a live radio.
        var radio = AppHost.Core.RadioId!;
        var hill = new ActivityStation("AB", "Hill", 0, 0) { IsRepeater = true };
        var readings = Enumerable.Range(0, 45).Select(i => new SurveyReading(
            new(43.4 + .001 * i, -80.45 + .001 * i), hill, SurveyResult.Heard,
            time.ToUnixTimeMilliseconds() + i * 1000, i % 16 - 11)).ToArray();
        long id = AppHost.Core.Db.SaveCoverage(radio, readings, 0)!.Value;
        var window = (Window)TopLevel.GetTopLevel(shell)!;
        window.Width = 1280;
        window.Height = 820;
        AppHost.GetPcLocation = () => throw new InvalidOperationException("Unexpected request for location");
        main.Navigate(Page.Map);
        pump(80);
        var map = main.Map;
        var previous = (map.CenterLatitude, map.CenterLongitude, map.Zoom);
        map.SelectPresetCommand.Execute(MapPreset.Coverage);
        map.CoverageMode = 2;
        void Finish(Task task)
        {
            for (int i = 0; !task.IsCompleted && i < 80; i++) pump(30);
            check(task.IsCompletedSuccessfully, "Local survey action");
        }
        Finish(map.ToggleHistoryCommand.ExecuteAsync(null));
        check(map.ChosenSurvey?.Id == id && map.HasSavedSurvey, "History is scoped to the active radio");
        Finish(map.OpenSurveyCommand.ExecuteAsync(null));
        pump(80);
        check(map.Markers.Count == 45 && map.Markers.Select(m => m.Color).Distinct().Count() == 3 &&
            map.Markers.All(m => m.Kind == MapMarkerKind.Sample), "Recorded coverage is coloured by signal");
        CheckSurveyLayout(window, check);
        shot("coverage-history");
        AppHost.GetPcLocation = null;
        map.ClearSurveyCommand.Execute(null);
        check(map.Markers.Count == 0 && AppHost.Core.Db.CoverageHistory(radio).Count == 1, "Clear does not delete history");
        map.SelectPresetCommand.Execute(MapPreset.Explore);
        check(previous == (map.CenterLatitude, map.CenterLongitude, map.Zoom), "Survey viewport is private");
        AppHost.Core.Db.DeleteCoverage(radio, id);
        main.Navigate(Page.Home);
    }
}
