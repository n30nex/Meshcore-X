using MC1.Windows.ViewModels;

internal static class MapPresetChecks
{
    public static void Run(MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        var map = main.Map;
        check(map.MixedLayers, "Advanced map layers can be combined");
        map.SelectPresetCommand.Execute(MapPreset.Coverage);
        check(map.IsCoverage && !map.MixedLayers && map.ShowHeat && map.HeatPoints.Count > 0,
            "Coverage isolates the reception heatmap");
        map.SelectPresetCommand.Execute(MapPreset.Live);
        check(map.IsLive && !map.MixedLayers && map.ShowLive && map.HeatPoints.Count == 0,
            "Live clears the heatmap");
        map.SelectPresetCommand.Execute(MapPreset.Paths);
        if (!map.HasRecentRoute)
            Console.WriteLine($"Paths state: preset={map.Preset} selected={map.SelectedRoute != null} choices={map.RouteChoices.Count} live={map.ShowLive} heat={map.ShowHeat} loading={map.ActivitySummary.StartsWith("Loading")}");
        check(map.IsPaths && !map.MixedLayers && map.ShowRecentPaths && map.HasRecentRoute &&
            map.SelectedRoute != null && !map.ShowLive && !map.ShowHeat, "Paths selects one recent route");
        foreach (var route in map.RouteChoices.Take(2))
        {
            map.SelectedRoute = route;
            var expected = route.Segments("#008F8A").ToList();
            check(map.HasRecentRoute && map.DisplayLines.Count == expected.Count &&
                map.DisplayLines.Zip(expected).All(pair => pair.First.Points.SequenceEqual(pair.Second.Points)),
                "Switching paths replaces the previous route, preserving gaps");
        }
        map.ToggleLayersCommand.Execute(null);
        check(map.LayersOpen, "Advanced map controls open on demand");
        map.ShowSegment((43.4, -80.5, "A"), (43.42, -80.48, "B"));
        check(map.IsPaths && map.HasPath && !map.ShowRecentPaths && !map.HasRecentRoute && !map.LayersOpen &&
            map.DisplayLines.Count == 1, "A focused segment replaces the recent route");
        map.SelectPresetCommand.Execute(MapPreset.Explore);
        check(map.IsExplore && !map.HasPath && map.DisplayLines.Count == 0 && !map.LayersOpen,
            "Explore clears the focused path");

        // Leave the combined view in place for the radio-switch checks.
        map.ShowLive = map.ShowHeat = true;
        for (var i = 0; i < 80 && map.HeatPoints.Count == 0; i++) pump(25);
        check(map.HeatPoints.Count > 0 && map.RouteChoices.Count >= 2,
            "Combined map layers recover after switching presets");
    }
}
