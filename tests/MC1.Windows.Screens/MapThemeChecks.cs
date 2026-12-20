using MC1.Windows.Services;
using MC1.Windows.Services.VectorTiles;
using MC1.Windows.ViewModels;

internal static class MapThemeChecks
{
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
        }
        finally { map.LayerId = original; }
    }
}
