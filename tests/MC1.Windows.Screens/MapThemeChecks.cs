using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using MC1.Windows.Services.VectorTiles;
using MC1.Windows.ViewModels;
using SkiaSharp;

internal static class MapThemeChecks
{
    private sealed class TrackedItems : List<object>, INotifyCollectionChanged
    {
        internal int Observers { get; private set; }
        public event NotifyCollectionChangedEventHandler? CollectionChanged
        {
            add => Observers++;
            remove => Observers--;
        }
    }

    private static void CheckSubscriptions(Window window, Action<bool, string> check)
    {
        var host = window.GetVisualDescendants().OfType<Grid>().First();
        var items = new TrackedItems();
        var markers = new TrackedItems();
        var probe = new MapControl { IsVisible = false, Markers = items, Lines = items };
        check(items.Observers == 0, "An unmounted map does not retain collection subscriptions");
        try
        {
            host.Children.Add(probe);
            check(items.Observers == 2, "Mounted map watches markers and paths");
            probe.Markers = markers;
            check(items.Observers == 1 && markers.Observers == 1, "Replacing markers drops the previous listener");
            host.Children.Remove(probe);
            check(items.Observers == 0 && markers.Observers == 0, "Closed map releases both listeners");
            host.Children.Add(probe);
            check(items.Observers == 1 && markers.Observers == 1, "Reopening the map restores exactly one listener per source");
        }
        finally { host.Children.Remove(probe); }
    }

    public static void CheckHome(Window window, MapViewModel map, Action<int> pump, Action<bool, string> check)
    {
        CheckSubscriptions(window, check);
        check(window.GetVisualDescendants().OfType<PathIcon>().Any(icon =>
                icon.Classes.Contains("navGlyph") && icon.IsEffectivelyVisible && icon.DataContext is NavItem),
            "Navigation uses the shared workspace icons");
        var recent = window.GetVisualDescendants().OfType<MapControl>().Single(c => c.Name == "RecentActivityMap");
        var original = map.LayerId;
        try
        {
            foreach (var layer in map.Layers)
            {
                map.SelectedLayer = layer;
                pump(2);
                check(recent.LayerId == layer.Id && TileService.Layer(AppHost.Core.Settings.Current.MapLayer).Id == layer.Id,
                    $"Home and the saved map style follow {layer.Id}");
            }
        }
        finally
        {
            map.LayerId = original;
            pump(2);
        }
    }

    public static void Run(MapViewModel map, Action<bool, string> check)
    {
        var original = map.LayerId;
        try
        {
            var dark = map.Layers.Single(layer => layer.Id == "Dark");
            var street = map.Layers.Single(layer => layer.Id == "Liberty");
            check(dark.IsDark && !street.IsDark && dark.IsVector && street.IsVector &&
                  dark.VectorSource == OpenFreeMapSource.Dark && street.VectorSource == OpenFreeMapSource.Liberty,
                "Each basemap uses its own OpenFreeMap style");
            check(street.Attribution.Contains("OpenMapTiles.org") && street.Attribution.Contains("OpenStreetMap contributors"),
                "Liberty credits both data providers on the map");
            check(TileService.CacheLayer(dark.Id) != TileService.CacheLayer(street.Id),
                "Dark and Liberty keep separate rendered tile caches");
            check(TileService.CacheLayer("Liberty") != "Liberty",
                "Liberty no longer reuses the old tiles with black pattern fills");

            map.SelectedLayer = dark;
            check(map.LayerId == "Dark" && AppHost.Core.Settings.Current.MapLayer == "Dark",
                "Dark is immediately available to other maps");
            map.SelectedLayer = street;
            map.SelectedLayer = null;
            check(map.LayerId == "Liberty" && AppHost.Core.Settings.Current.MapLayer == "Liberty",
                "Street selection persists when the picker detaches");

            var night = dark.VectorSource!.GetStyleAsync(offlineOnly: true).GetAwaiter().GetResult();
            var day = street.VectorSource!.GetStyleAsync(offlineOnly: true).GetAwaiter().GetResult();
            check(day.SourceUrl == night.SourceUrl && day.SourceUrl == "https://tiles.openfreemap.org/planet",
                "Bundled basemaps share a vector source without a network request");
            check(day.WithLabelLanguage("fr").Layers.Any(layer =>
                    layer.Layout["text-field"]?.ToJsonString().Contains("name:fr") == true),
                "Liberty supports French place names");

            var boundary = day.Layers.Single(layer => layer.Id == "boundary_3");
            var area = new VectorFeature(GeometryKind.LineString, new() { ["admin_level"] = 4d }, []);
            check(StyleEval.Filter(boundary.Filter, new(13, area)),
                "Liberty draws provincial administrative boundaries");

            // Exercise the actual 2D renderer with a synthetic road. This needs no map downloads.
            var tile = new VectorTile();
            var road = new VectorFeature(GeometryKind.LineString, new() { ["class"] = "motorway" },
                [[(0f, 1024f), (2048f, 1024f)]]);
            tile.Layers["transportation"] = new VectorLayer("transportation", 4096, [road]);
            static byte[] Render(MapStyle style, VectorTile tile) =>
                VectorTileRenderer.RenderPng(style, tile, 13, 1, 0, 0, 128);
            var darkRoad = Render(night, tile);
            var lightRoad = Render(day, tile);
            check(!darkRoad.SequenceEqual(lightRoad) &&
                  !darkRoad.SequenceEqual(Render(night, new())) && !lightRoad.SequenceEqual(Render(day, new())),
                "Both offline styles draw roads, with distinct colours");
            CheckPattern(day, "landcover_wetland", "landcover", "wetland", check);
            CheckPattern(day, "road_area_pattern", "transportation", "pedestrian", check);
        }
        finally { map.LayerId = original; }
    }

    private static void CheckPattern(MapStyle day, string layerId, string source, string featureClass,
        Action<bool, string> check)
    {
        var layer = day.Layers.Single(l => l.Id == layerId);
        var polygon = new VectorFeature(GeometryKind.Polygon, new() { ["class"] = featureClass },
            [[(256f, 256f), (1792f, 256f), (1792f, 1792f), (256f, 1792f), (256f, 256f)]]);
        check(layer.ShowsAt(13) && layer.SourceLayer == source && StyleEval.Filter(layer.Filter, new(13, polygon)),
            $"Liberty {layerId} matches its polygon at street zoom");

        var tile = new VectorTile();
        tile.Layers[source] = new VectorLayer(source, 4096, [polygon]);
        using var image = SKBitmap.Decode(VectorTileRenderer.RenderPng(day, tile, 13, 1, 0, 0, 512));
        var background = image.GetPixel(16, 16);
        // The polygon spans pixels 64..448. Only sample its interior so antialiased
        // edges and road outlines cannot make a flat fill look textured.
        int changed = 0, darkest = 765, lightest = 0;
        for (int y = 160; y < 352; y++)
        for (int x = 160; x < 352; x++)
        {
            var color = image.GetPixel(x, y);
            if (color != background) changed++;
            int brightness = color.Red + color.Green + color.Blue;
            darkest = Math.Min(darkest, brightness);
            lightest = Math.Max(lightest, brightness);
        }
        check(darkest > 3 * 80 && changed > 192 * 192 / 100,
            $"Liberty {layerId} is visible without a black fill");
        check(lightest - darkest >= 6, $"Liberty {layerId} has interior texture at 512 px");
    }
}
